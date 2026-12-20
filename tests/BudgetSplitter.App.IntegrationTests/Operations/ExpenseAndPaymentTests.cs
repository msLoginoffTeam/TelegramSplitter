using System.Net;
using System.Net.Http.Json;
using BudgetSplitter.App.Authentication;
using BudgetSplitter.App.IntegrationTests.Infrastructure;
using BudgetSplitter.Common.Dtos;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;
using BudgetSplitter.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.IntegrationTests.Operations;

public sealed class ExpenseAndPaymentTests(PostgreSqlFixture database) : IntegrationTestBase(database)
{
    [Fact]
    public async Task GetMemberExpenses_ReturnsCompactMemberViewAndFiltersInvolvement()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var adminId = data.MemberIds[GroupTestTelegramIds.Admin];
        var participantOnlyId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);
        var payerOnlyId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            memberId,
            data.UserIds[GroupTestTelegramIds.Member],
            [(ownerId, 100)]);
        var bothId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            memberId,
            data.UserIds[GroupTestTelegramIds.Member],
            [(memberId, 40), (ownerId, 60)]);
        await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            adminId,
            data.UserIds[GroupTestTelegramIds.Admin],
            [(ownerId, 100)]);

        await using (var db = GroupTestData.CreateDbContext(Database))
        {
            var expenses = await db.Expenses.Where(expense =>
                    expense.Id == participantOnlyId || expense.Id == payerOnlyId || expense.Id == bothId)
                .ToListAsync();
            expenses.Single(expense => expense.Id == participantOnlyId).Title = "Participant only";
            expenses.Single(expense => expense.Id == payerOnlyId).Title = "Payer only";
            expenses.Single(expense => expense.Id == bothId).Title = "Both";
            db.Payments.Add(new Payment
            {
                GroupId = data.GroupId,
                ExpenseId = participantOnlyId,
                FromMemberId = memberId,
                ToMemberId = ownerId,
                CreatedByUserId = data.UserIds[GroupTestTelegramIds.Member],
                Amount = 10
            });
            await db.SaveChangesAsync();
        }

        using var allResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/members/{memberId}/expenses?involvement=all",
            GroupTestTelegramIds.Viewer);
        var allExpenses = await allResponse.Content.ReadFromJsonAsync<List<MemberExpenseResponseDto>>();

        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        Assert.NotNull(allExpenses);
        Assert.Equal(3, allExpenses.Count);
        var participantOnly = allExpenses.Single(expense => expense.Id == participantOnlyId);
        Assert.False(participantOnly.IsPayer);
        Assert.Equal(30, participantOnly.ShareAmount);
        Assert.Equal(10, participantOnly.PaidAmount);
        Assert.False(participantOnly.IsPaid);
        var payerOnly = allExpenses.Single(expense => expense.Id == payerOnlyId);
        Assert.True(payerOnly.IsPayer);
        Assert.Null(payerOnly.ShareAmount);
        var both = allExpenses.Single(expense => expense.Id == bothId);
        Assert.True(both.IsPayer);
        Assert.Equal(40, both.ShareAmount);

        using var payerResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/members/{memberId}/expenses?involvement=payer",
            GroupTestTelegramIds.Viewer);
        var payerExpenses = await payerResponse.Content.ReadFromJsonAsync<List<MemberExpenseResponseDto>>();

        Assert.Equal(HttpStatusCode.OK, payerResponse.StatusCode);
        Assert.NotNull(payerExpenses);
        Assert.Equal(2, payerExpenses.Count);
        Assert.All(payerExpenses, expense => Assert.True(expense.IsPayer));
        Assert.Contains(payerExpenses, expense => expense.Id == payerOnlyId);
        Assert.Contains(payerExpenses, expense => expense.Id == bothId);

        using var participantResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/members/{memberId}/expenses?involvement=participant",
            GroupTestTelegramIds.Viewer);
        var participantExpenses = await participantResponse.Content.ReadFromJsonAsync<List<MemberExpenseResponseDto>>();

        Assert.Equal(HttpStatusCode.OK, participantResponse.StatusCode);
        Assert.NotNull(participantExpenses);
        Assert.Equal(2, participantExpenses.Count);
        Assert.All(participantExpenses, expense => Assert.NotNull(expense.ShareAmount));
        Assert.Contains(participantExpenses, expense => expense.Id == participantOnlyId);
        Assert.Contains(participantExpenses, expense => expense.Id == bothId);
    }

    [Fact]
    public async Task GetMemberExpenses_RejectsUserOutsideGroup()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/members/{Guid.NewGuid()}/expenses",
            GroupTestTelegramIds.Viewer);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateExpense_StoresExplicitFullyDistributedShares()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Dinner",
            TotalAmount = 100,
            PayerMemberId = ownerId,
            Shares =
            [
                new ExpenseShareCreateDto { MemberId = ownerId, Amount = 70 },
                new ExpenseShareCreateDto { MemberId = memberId, Amount = 30 }
            ]
        };

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member,
            JsonContent.Create(requestDto));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = GroupTestData.CreateDbContext(Database);
        var expense = await db.Expenses.Include(expense => expense.Shares).SingleAsync();
        Assert.Equal(data.UserIds[GroupTestTelegramIds.Member], expense.CreatedByUserId);
        Assert.Equal(ownerId, expense.PayerMemberId);
        Assert.False(expense.IsDraft);
        Assert.Equal(100, expense.Shares.Sum(share => share.Amount));
        Assert.Contains(expense.Shares, share => share.MemberId == ownerId && share.Amount == 70);
        Assert.Contains(expense.Shares, share => share.MemberId == memberId && share.Amount == 30);
    }

    [Fact]
    public async Task CreateExpense_RejectsInvalidParticipantsAndDoesNotPersistAnything()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Invalid expense",
            TotalAmount = 100,
            PayerMemberId = ownerId,
            Shares =
            [
                new ExpenseShareCreateDto { MemberId = memberId, Amount = 20 },
                new ExpenseShareCreateDto { MemberId = memberId, Amount = 20 }
            ]
        };

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member,
            JsonContent.Create(requestDto));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = GroupTestData.CreateDbContext(Database);
        Assert.Equal(0, await db.Expenses.CountAsync());
        Assert.Equal(0, await db.ExpenseShares.CountAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CreateExpense_RejectsNonPositiveTotal(decimal totalAmount)
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Invalid total",
            TotalAmount = totalAmount,
            PayerMemberId = data.MemberIds[GroupTestTelegramIds.Owner]
        };

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member,
            JsonContent.Create(requestDto));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DraftExpense_ExcludesItsSharesUntilFullyDistributedButKeepsRecordedPayments()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];

        using var createResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new CreateExpenseRequestDto
            {
                Title = "Не до конца распределено",
                TotalAmount = 100,
                PayerMemberId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { MemberId = ownerId, Amount = 20 },
                    new ExpenseShareCreateDto { MemberId = memberId, Amount = 30 }
                ]
            }));
        var draft = await createResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        Assert.NotNull(draft);
        Assert.True(draft.IsDraft);
        Assert.Equal(50, draft.Shares.Sum(share => share.Amount));
        Assert.All(await GetBalancesAsync(data.GroupId), balance => Assert.Equal(0, balance.Balance));

        using var listResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member);
        var expenses = await listResponse.Content.ReadFromJsonAsync<List<ExpenseResponseDto>>();
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Contains(expenses!, expense => expense.Id == draft.Id && expense.IsDraft);

        using var paymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = draft.Id,
                FromMemberId = memberId,
                Amount = 50
            }));
        Assert.Equal(HttpStatusCode.OK, paymentResponse.StatusCode);

        var balancesAfterPayment = await GetBalancesAsync(data.GroupId);
        Assert.Equal(-50, balancesAfterPayment.Single(balance => balance.MemberId == ownerId).Balance);
        Assert.Equal(50, balancesAfterPayment.Single(balance => balance.MemberId == memberId).Balance);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{draft.Id}",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseRequestDto
            {
                Title = draft.Title,
                TotalAmount = 100,
                PayerMemberId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { MemberId = ownerId, Amount = 20 },
                    new ExpenseShareCreateDto { MemberId = memberId, Amount = 80 }
                ]
            }));
        var completedExpense = await updateResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.NotNull(completedExpense);
        Assert.False(completedExpense.IsDraft);
        var completedBalances = await GetBalancesAsync(data.GroupId);
        Assert.Equal(30, completedBalances.Single(balance => balance.MemberId == ownerId).Balance);
        Assert.Equal(-30, completedBalances.Single(balance => balance.MemberId == memberId).Balance);
    }

    [Fact]
    public async Task ExpensePayment_OverpaymentIsAllowedAndBecomesGroupCredit()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);

        using var paymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromMemberId = memberId,
                Amount = 50
            }));
        Assert.Equal(HttpStatusCode.OK, paymentResponse.StatusCode);

        using var expenseResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Member);
        var expense = await expenseResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.NotNull(expense);
        var memberShare = expense.Shares.Single(share => share.MemberId == memberId);
        Assert.True(memberShare.IsPaid);
        Assert.True(memberShare.IsPaidByPayments);
        Assert.Equal(50, memberShare.PaidAmount);
        Assert.Equal(20, memberShare.OverpaymentAmount);

        var balances = await GetBalancesAsync(data.GroupId);
        Assert.Equal(-20, balances.Single(balance => balance.MemberId == ownerId).Balance);
        Assert.Equal(20, balances.Single(balance => balance.MemberId == memberId).Balance);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseRequestDto
            {
                Title = "Уменьшенная доля при переплате",
                TotalAmount = 100,
                PayerMemberId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { MemberId = ownerId, Amount = 80 },
                    new ExpenseShareCreateDto { MemberId = memberId, Amount = 20 }
                ]
            }));

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
    }

    [Fact]
    public async Task ExpenseParticipants_UseExplicitSharesAndCanReturnExpenseToDraft()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Member],
            [(ownerId, 70), (memberId, 30)]);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new ExpenseShareCreateDto { MemberId = ownerId, Amount = 20 }));
        using var removeResponse = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants/{ownerId}",
            GroupTestTelegramIds.Member);

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);

        await using var db = GroupTestData.CreateDbContext(Database);
        var expense = await db.Expenses
            .Include(candidate => candidate.Shares)
            .SingleAsync(candidate => candidate.Id == expenseId);
        Assert.True(expense.IsDraft);
        Assert.DoesNotContain(expense.Shares, share => share.MemberId == ownerId);
        Assert.Contains(expense.Shares, share => share.MemberId == memberId && share.Amount == 30);
    }

    [Fact]
    public async Task DeleteExpense_MemberCanDeleteOwnButCannotDeleteAnotherUsersExpense()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var ownExpenseId = await GroupTestData.SeedExpenseAsync(Database, data.GroupId, ownerId, data.UserIds[GroupTestTelegramIds.Member]);
        var foreignExpenseId = await GroupTestData.SeedExpenseAsync(Database, data.GroupId, ownerId, data.UserIds[GroupTestTelegramIds.Owner]);

        using var ownResponse = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/expenses/{ownExpenseId}",
            GroupTestTelegramIds.Member);
        using var foreignResponse = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/expenses/{foreignExpenseId}",
            GroupTestTelegramIds.Member);

        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteExpense_SoftDeletesLinkedPaymentsAndExcludesThemFromAllCalculations()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);

        using var createPaymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromMemberId = memberId,
                Amount = 30,
                Description = "Returned after dinner"
            }));
        var payment = await createPaymentResponse.Content.ReadFromJsonAsync<PaymentResponseDto>();

        Assert.Equal(HttpStatusCode.OK, createPaymentResponse.StatusCode);
        Assert.NotNull(payment);

        using var deleteResponse = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Owner);

        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);

        using var expensesResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member);
        var activeExpenses = await expensesResponse.Content.ReadFromJsonAsync<List<ExpenseResponseDto>>();
        Assert.Equal(HttpStatusCode.OK, expensesResponse.StatusCode);
        Assert.DoesNotContain(activeExpenses!, expense => expense.Id == expenseId);

        using var paymentsResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/payments",
            GroupTestTelegramIds.Member);
        var activePayments = await paymentsResponse.Content.ReadFromJsonAsync<List<PaymentResponseDto>>();
        Assert.Equal(HttpStatusCode.OK, paymentsResponse.StatusCode);
        Assert.DoesNotContain(activePayments!, existingPayment => existingPayment.Id == payment.Id);
        Assert.All(await GetBalancesAsync(data.GroupId), balance => Assert.Equal(0, balance.Balance));

        await using var db = GroupTestData.CreateDbContext(Database);
        var deletedExpense = await db.Expenses.IgnoreQueryFilters()
            .SingleAsync(expense => expense.Id == expenseId);
        var deletedPayment = await db.Payments.IgnoreQueryFilters()
            .SingleAsync(existingPayment => existingPayment.Id == payment.Id);

        Assert.True(deletedExpense.IsDeleted);
        Assert.NotNull(deletedExpense.DeletedAtUtc);
        Assert.True(deletedPayment.IsDeleted);
        Assert.NotNull(deletedPayment.DeletedAtUtc);
        Assert.Equal(expenseId, deletedPayment.DeletedWithExpenseId);
    }

    [Fact]
    public async Task UpdateExpenseTotalAmount_AllowsPayerWithoutAnExplicitShareAndMakesExpenseDraft()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(memberId, 30)]);

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/totalAmount",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(120m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = GroupTestData.CreateDbContext(Database);
        var expense = await db.Expenses.SingleAsync(candidate => candidate.Id == expenseId);
        Assert.Equal(120, expense.TotalAmount);
        Assert.True(expense.IsDraft);
    }

    [Fact]
    public async Task DirectPayment_RejectsSelfTransferAndNonPositiveAmount()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];

        using var selfResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/direct",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreateDirectPaymentRequestDto { FromMemberId = ownerId, ToMemberId = ownerId, Amount = 10 }));
        using var zeroResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/direct",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreateDirectPaymentRequestDto
            {
                FromMemberId = ownerId,
                ToMemberId = data.MemberIds[GroupTestTelegramIds.Admin],
                Amount = 0
            }));

        Assert.Equal(HttpStatusCode.BadRequest, selfResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, zeroResponse.StatusCode);
    }

    [Fact]
    public async Task DirectPayment_AuthorCanUpdateOwnWhileAdminCanUpdateAny()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var requestDto = new CreateDirectPaymentRequestDto
        {
            FromMemberId = data.MemberIds[GroupTestTelegramIds.Owner],
            ToMemberId = data.MemberIds[GroupTestTelegramIds.Admin],
            Amount = 10
        };

        using var createResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/direct",
            GroupTestTelegramIds.Member,
            JsonContent.Create(requestDto));
        var payment = await createResponse.Content.ReadFromJsonAsync<PaymentResponseDto>();
        Assert.NotNull(payment);

        using var authorUpdateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/payments/{payment.Id}",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new UpdatePaymentRequestDto { Amount = 15 }));
        using var adminUpdateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/payments/{payment.Id}",
            GroupTestTelegramIds.Admin,
            JsonContent.Create(new UpdatePaymentRequestDto { Amount = 20 }));

        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, authorUpdateResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, adminUpdateResponse.StatusCode);
        await using var db = GroupTestData.CreateDbContext(Database);
        Assert.Equal(20, await db.Payments.Where(existingPayment => existingPayment.Id == payment.Id).Select(existingPayment => existingPayment.Amount).SingleAsync());
    }

    [Fact]
    public async Task ExpensePayment_UpdateAndDeleteKeepSharePaidStateInSync()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);

        using var createResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto { ExpenseId = expenseId, FromMemberId = memberId, Amount = 30 }));
        var payment = await createResponse.Content.ReadFromJsonAsync<PaymentResponseDto>();
        Assert.NotNull(payment);
        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        Assert.True(await GetShareIsPaidAsync(data.GroupId, expenseId, memberId));

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/payments/{payment.Id}",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new UpdatePaymentRequestDto { Amount = 20 }));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.False(await GetShareIsPaidAsync(data.GroupId, expenseId, memberId));

        using var deleteResponse = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/payments/{payment.Id}",
            GroupTestTelegramIds.Member);
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        Assert.False(await GetShareIsPaidAsync(data.GroupId, expenseId, memberId));
    }

    [Fact]
    public async Task ManualSettlement_ChangesOnlyShareStatusAndCanBeReverted()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);
        var balancesBefore = await GetBalancesAsync(data.GroupId);

        using var settleResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants/{memberId}/settlement",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseShareSettlementRequestDto { IsManuallySettled = true }));
        var settledExpense = await settleResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, settleResponse.StatusCode);
        Assert.NotNull(settledExpense);
        var settledShare = settledExpense.Shares.Single(share => share.MemberId == memberId);
        Assert.True(settledShare.IsPaid);
        Assert.False(settledShare.IsPaidByPayments);
        Assert.True(settledShare.IsManuallySettled);
        Assert.Equal(balancesBefore, await GetBalancesAsync(data.GroupId));

        using var revertResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants/{memberId}/settlement",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseShareSettlementRequestDto { IsManuallySettled = false }));
        var revertedExpense = await revertResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, revertResponse.StatusCode);
        Assert.NotNull(revertedExpense);
        var revertedShare = revertedExpense.Shares.Single(share => share.MemberId == memberId);
        Assert.False(revertedShare.IsPaid);
        Assert.False(revertedShare.IsPaidByPayments);
        Assert.False(revertedShare.IsManuallySettled);
    }

    [Fact]
    public async Task ManualSettlement_RejectsShareAlreadyPaidByExpensePayments()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.MemberIds[GroupTestTelegramIds.Owner];
        var memberId = data.MemberIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            data.UserIds[GroupTestTelegramIds.Owner],
            [(ownerId, 70), (memberId, 30)]);

        using var paymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromMemberId = memberId,
                Amount = 30
            }));
        Assert.Equal(HttpStatusCode.OK, paymentResponse.StatusCode);

        using var settlementResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants/{memberId}/settlement",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseShareSettlementRequestDto { IsManuallySettled = false }));

        Assert.Equal(HttpStatusCode.BadRequest, settlementResponse.StatusCode);
    }

    [Fact]
    public async Task Guests_CanPayAndOweWithoutAccounts()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        await using var db = GroupTestData.CreateDbContext(Database);
        var payer = new GroupMember { GroupId = data.GroupId, DisplayName = "Guest payer" };
        var debtor = new GroupMember { GroupId = data.GroupId, DisplayName = "Guest debtor", ExpectedUsername = "pending" };
        db.GroupMembers.AddRange(payer, debtor);
        await db.SaveChangesAsync();

        using var created = await SendAuthenticatedAsync(HttpMethod.Post, $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Member, JsonContent.Create(new CreateExpenseRequestDto
            {
                Title = "Taxi", TotalAmount = 100, PayerMemberId = payer.Id,
                Shares = [new ExpenseShareCreateDto { MemberId = debtor.Id, Amount = 100 }]
            }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var expense = await db.Expenses.SingleAsync();
        Assert.Null(expense.PayerId);
        Assert.Equal(data.UserIds[GroupTestTelegramIds.Member], expense.CreatedByUserId);

        using var paid = await SendAuthenticatedAsync(HttpMethod.Post, $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member, JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expense.Id, FromMemberId = debtor.Id, Amount = 35
            }));
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var balances = await GetBalancesAsync(data.GroupId);
        Assert.Contains((payer.Id, 65m), balances);
        Assert.Contains((debtor.Id, -65m), balances);
        Assert.Equal(0, balances.Sum(b => b.Balance));
        Assert.False(await db.MemberPermissions.AnyAsync(p => p.MemberId == payer.Id || p.MemberId == debtor.Id));
        Assert.True(await db.AuditLogEntries.AnyAsync(e => e.SubjectType == "Payment" &&
            e.NewValuesJson!.Contains("Guest payer") && e.NewValuesJson.Contains("Guest debtor")));
    }

    [Fact]
    public async Task RemovedMember_KeepsDebtButLosesAccessAndCannotReceiveNewPayments()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var owner = data.UserIds[GroupTestTelegramIds.Owner];
        var viewer = data.MemberIds[GroupTestTelegramIds.Viewer];
        var expense = await GroupTestData.SeedExpenseAsync(Database, data.GroupId,
            data.MemberIds[GroupTestTelegramIds.Owner], owner, [(viewer, 100)]);
        using var removed = await SendAuthenticatedAsync(HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/users/{data.UserIds[GroupTestTelegramIds.Viewer]}", GroupTestTelegramIds.Owner);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        using var denied = await SendAuthenticatedAsync(HttpMethod.Get,
            $"/api/groups/{data.GroupId}", GroupTestTelegramIds.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var paid = await SendAuthenticatedAsync(HttpMethod.Post, $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Owner, JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expense, FromMemberId = viewer, Amount = 35
            }));
        Assert.Equal(HttpStatusCode.BadRequest, paid.StatusCode);
        var balances = await GetBalancesAsync(data.GroupId);
        Assert.Contains((viewer, -100m), balances);
        Assert.Equal(0, balances.Sum(b => b.Balance));
    }

    private async Task<bool> GetShareIsPaidAsync(Guid groupId, Guid expenseId, Guid memberId)
    {
        using var response = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{groupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Member);
        var expense = await response.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(expense);
        return expense.Shares.Single(share => share.MemberId == memberId).IsPaid;
    }

    private async Task<IReadOnlyList<(Guid MemberId, decimal Balance)>> GetBalancesAsync(Guid groupId)
    {
        using var response = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{groupId}/balance",
            GroupTestTelegramIds.Member);
        var balance = await response.Content.ReadFromJsonAsync<BalanceResponseDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(balance);
        return balance.Balances
            .OrderBy(item => item.MemberId)
            .Select(item => (item.MemberId, item.Balance))
            .ToList();
    }

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(HttpMethod method, string uri, long telegramId, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName, TelegramInitDataBuilder.Create(telegramId));
        return await Client.SendAsync(request);
    }
}
