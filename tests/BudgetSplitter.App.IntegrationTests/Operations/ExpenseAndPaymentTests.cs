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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var adminId = data.UserIds[GroupTestTelegramIds.Admin];
        var participantOnlyId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
            [(ownerId, 70), (memberId, 30)]);
        var payerOnlyId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            memberId,
            memberId,
            [(ownerId, 100)]);
        var bothId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            memberId,
            memberId,
            [(memberId, 40), (ownerId, 60)]);
        await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            adminId,
            adminId,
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
                FromUserId = memberId,
                ToUserId = ownerId,
                CreatedByUserId = memberId,
                Amount = 10
            });
            await db.SaveChangesAsync();
        }

        using var allResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/users/{memberId}/expenses?involvement=all",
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
            $"/api/groups/{data.GroupId}/users/{memberId}/expenses?involvement=payer",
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
            $"/api/groups/{data.GroupId}/users/{memberId}/expenses?involvement=participant",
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
            $"/api/groups/{data.GroupId}/users/{Guid.NewGuid()}/expenses",
            GroupTestTelegramIds.Viewer);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateExpense_StoresExplicitFullyDistributedShares()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Dinner",
            TotalAmount = 100,
            PayerId = ownerId,
            Shares =
            [
                new ExpenseShareCreateDto { UserId = ownerId, Amount = 70 },
                new ExpenseShareCreateDto { UserId = memberId, Amount = 30 }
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
        Assert.Equal(memberId, expense.CreatedByUserId);
        Assert.Equal(ownerId, expense.PayerId);
        Assert.False(expense.IsDraft);
        Assert.Equal(100, expense.Shares.Sum(share => share.Amount));
        Assert.Contains(expense.Shares, share => share.UserId == ownerId && share.Amount == 70);
        Assert.Contains(expense.Shares, share => share.UserId == memberId && share.Amount == 30);
    }

    [Fact]
    public async Task CreateExpense_RejectsInvalidParticipantsAndDoesNotPersistAnything()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Invalid expense",
            TotalAmount = 100,
            PayerId = ownerId,
            Shares =
            [
                new ExpenseShareCreateDto { UserId = memberId, Amount = 20 },
                new ExpenseShareCreateDto { UserId = memberId, Amount = 20 }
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
            PayerId = data.UserIds[GroupTestTelegramIds.Owner]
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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];

        using var createResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new CreateExpenseRequestDto
            {
                Title = "Не до конца распределено",
                TotalAmount = 100,
                PayerId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { UserId = ownerId, Amount = 20 },
                    new ExpenseShareCreateDto { UserId = memberId, Amount = 30 }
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
                FromUserId = memberId,
                Amount = 50
            }));
        Assert.Equal(HttpStatusCode.OK, paymentResponse.StatusCode);

        var balancesAfterPayment = await GetBalancesAsync(data.GroupId);
        Assert.Equal(-50, balancesAfterPayment.Single(balance => balance.UserId == ownerId).Balance);
        Assert.Equal(50, balancesAfterPayment.Single(balance => balance.UserId == memberId).Balance);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{draft.Id}",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseRequestDto
            {
                Title = draft.Title,
                TotalAmount = 100,
                PayerId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { UserId = ownerId, Amount = 20 },
                    new ExpenseShareCreateDto { UserId = memberId, Amount = 80 }
                ]
            }));
        var completedExpense = await updateResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.NotNull(completedExpense);
        Assert.False(completedExpense.IsDraft);
        var completedBalances = await GetBalancesAsync(data.GroupId);
        Assert.Equal(30, completedBalances.Single(balance => balance.UserId == ownerId).Balance);
        Assert.Equal(-30, completedBalances.Single(balance => balance.UserId == memberId).Balance);
    }

    [Fact]
    public async Task ExpensePayment_OverpaymentIsAllowedAndBecomesGroupCredit()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
            [(ownerId, 70), (memberId, 30)]);

        using var paymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromUserId = memberId,
                Amount = 50
            }));
        Assert.Equal(HttpStatusCode.OK, paymentResponse.StatusCode);

        using var expenseResponse = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Member);
        var expense = await expenseResponse.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.NotNull(expense);
        var memberShare = expense.Shares.Single(share => share.UserId == memberId);
        Assert.True(memberShare.IsPaid);
        Assert.True(memberShare.IsPaidByPayments);
        Assert.Equal(50, memberShare.PaidAmount);
        Assert.Equal(20, memberShare.OverpaymentAmount);

        var balances = await GetBalancesAsync(data.GroupId);
        Assert.Equal(-20, balances.Single(balance => balance.UserId == ownerId).Balance);
        Assert.Equal(20, balances.Single(balance => balance.UserId == memberId).Balance);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Owner,
            JsonContent.Create(new UpdateExpenseRequestDto
            {
                Title = "Уменьшенная доля при переплате",
                TotalAmount = 100,
                PayerId = ownerId,
                Shares =
                [
                    new ExpenseShareCreateDto { UserId = ownerId, Amount = 80 },
                    new ExpenseShareCreateDto { UserId = memberId, Amount = 20 }
                ]
            }));

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
    }

    [Fact]
    public async Task ExpenseParticipants_UseExplicitSharesAndCanReturnExpenseToDraft()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            memberId,
            [(ownerId, 70), (memberId, 30)]);

        using var updateResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/participants",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new ExpenseShareCreateDto { UserId = ownerId, Amount = 20 }));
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
        Assert.DoesNotContain(expense.Shares, share => share.UserId == ownerId);
        Assert.Contains(expense.Shares, share => share.UserId == memberId && share.Amount == 30);
    }

    [Fact]
    public async Task DeleteExpense_MemberCanDeleteOwnButCannotDeleteAnotherUsersExpense()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var ownExpenseId = await GroupTestData.SeedExpenseAsync(Database, data.GroupId, ownerId, memberId);
        var foreignExpenseId = await GroupTestData.SeedExpenseAsync(Database, data.GroupId, ownerId, ownerId);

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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
            [(ownerId, 70), (memberId, 30)]);

        using var createPaymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromUserId = memberId,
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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];

        using var selfResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/direct",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreateDirectPaymentRequestDto { FromUserId = ownerId, ToUserId = ownerId, Amount = 10 }));
        using var zeroResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/direct",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreateDirectPaymentRequestDto
            {
                FromUserId = ownerId,
                ToUserId = data.UserIds[GroupTestTelegramIds.Admin],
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
            FromUserId = data.UserIds[GroupTestTelegramIds.Owner],
            ToUserId = data.UserIds[GroupTestTelegramIds.Admin],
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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
            [(ownerId, 70), (memberId, 30)]);

        using var createResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto { ExpenseId = expenseId, FromUserId = memberId, Amount = 30 }));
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
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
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
        var settledShare = settledExpense.Shares.Single(share => share.UserId == memberId);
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
        var revertedShare = revertedExpense.Shares.Single(share => share.UserId == memberId);
        Assert.False(revertedShare.IsPaid);
        Assert.False(revertedShare.IsPaidByPayments);
        Assert.False(revertedShare.IsManuallySettled);
    }

    [Fact]
    public async Task ManualSettlement_RejectsShareAlreadyPaidByExpensePayments()
    {
        var data = await GroupTestData.SeedGroupAsync(Database);
        var ownerId = data.UserIds[GroupTestTelegramIds.Owner];
        var memberId = data.UserIds[GroupTestTelegramIds.Member];
        var expenseId = await GroupTestData.SeedExpenseAsync(
            Database,
            data.GroupId,
            ownerId,
            ownerId,
            [(ownerId, 70), (memberId, 30)]);

        using var paymentResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/payments/expense",
            GroupTestTelegramIds.Member,
            JsonContent.Create(new CreatePaymentForExpenseRequestDto
            {
                ExpenseId = expenseId,
                FromUserId = memberId,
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

    private async Task<bool> GetShareIsPaidAsync(Guid groupId, Guid expenseId, Guid userId)
    {
        using var response = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{groupId}/expenses/{expenseId}",
            GroupTestTelegramIds.Member);
        var expense = await response.Content.ReadFromJsonAsync<ExpenseResponseDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(expense);
        return expense.Shares.Single(share => share.UserId == userId).IsPaid;
    }

    private async Task<IReadOnlyList<(Guid UserId, decimal Balance)>> GetBalancesAsync(Guid groupId)
    {
        using var response = await SendAuthenticatedAsync(
            HttpMethod.Get,
            $"/api/groups/{groupId}/balance",
            GroupTestTelegramIds.Member);
        var balance = await response.Content.ReadFromJsonAsync<BalanceResponseDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(balance);
        return balance.Balances
            .OrderBy(item => item.UserId)
            .Select(item => (item.UserId, item.Balance))
            .ToList();
    }

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(HttpMethod method, string uri, long telegramId, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName, TelegramInitDataBuilder.Create(telegramId));
        return await Client.SendAsync(request);
    }
}
