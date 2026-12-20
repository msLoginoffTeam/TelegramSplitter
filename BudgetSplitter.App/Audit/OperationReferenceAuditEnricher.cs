using AuditLogLens.Changes;
using AuditLogLens.Enrichment;
using AuditLogLens.Enrichment.Context;
using AuditLogLens.Enrichment.Extensions;
using Persistence;

namespace BudgetSplitter.App.Audit;

public sealed class OperationReferenceAuditEnricher : AuditEntityEnricherBase
{
    public override bool CanHandle(Type entityType)
        => entityType is not null &&
           (entityType == typeof(Expense) || entityType == typeof(ExpenseShare) || entityType == typeof(Payment));

    public override void Configure(IAuditEnrichmentPlanBuilder builder)
    {
        builder.Lookup<Expense, Guid>(expense => expense.Id, ExtractExpenseIds);
        builder.Lookup<GroupMember, Guid>(m => m.Id, change => ExtractOperationReferences(change)
            .Where(r => r.FieldName != "Author").Select(r => (object?)r.ReferenceId));
        builder.Lookup<User, Guid>(user => user.Id, change => ExtractOperationReferences(change)
            .Where(r => r.FieldName == "Author").Select(r => (object?)r.ReferenceId));
    }

    protected override Task AfterMergeChangeAsync(
        AuditEnrichmentContext context,
        AuditChange change,
        CancellationToken cancellationToken = default)
    {
        var expensesById = context
            .GetLoaded<Expense>(nameof(Expense.Id))
            .ToDictionary(expense => expense.Id);
        var membersById = context.GetLoaded<GroupMember>(nameof(GroupMember.Id))
            .ToDictionary(m => m.Id, m => m.Label);
        var usersById = context
            .GetLoaded<User>(nameof(User.Id))
            .ToDictionary(user => user.Id, FormatUser);

        var expenseId = ExtractExpenseIds(change).OfType<Guid>().FirstOrDefault();
        if (expenseId != Guid.Empty && expensesById.TryGetValue(expenseId, out var expense))
        {
            if (!change.ExtraValues.ContainsKey(AuditMetadataKeys.GroupId))
            {
                change.SetExtraValue(AuditMetadataKeys.GroupId, expense.GroupId);
            }
            AddContextValue(change, "ExpenseTitle", expense.Title);
        }

        if (change.Entity is Expense operationExpense)
        {
            AddContextValue(change, "ExpenseTitle", operationExpense.Title, onlyWhenMissing: true);

            if (WasSoftDeleted(change))
            {
                AddContextValue(
                    change,
                    nameof(Expense.TotalAmount),
                    operationExpense.TotalAmount,
                    onlyWhenMissing: true);
            }
        }

        if (change.Entity is Payment payment && WasSoftDeleted(change))
        {
            AddContextValue(change, nameof(Payment.Amount), payment.Amount, onlyWhenMissing: true);
            AddContextValue(change, nameof(Payment.Description), payment.Description, onlyWhenMissing: true);
            AddContextValue(change, nameof(Payment.Timestamp), payment.Timestamp, onlyWhenMissing: true);
        }

        foreach (var reference in ExtractOperationReferences(change))
        {
            var labels = reference.FieldName == "Author" ? usersById : membersById;
            if (labels.TryGetValue(reference.ReferenceId, out var userName))
            {
                AddContextValue(change, reference.FieldName, userName);
            }
        }

        return Task.CompletedTask;
    }

    private static IEnumerable<object?> ExtractExpenseIds(AuditChange change)
    {
        var expenseId = change.Entity switch
        {
            ExpenseShare share => share.ExpenseId,
            Payment payment => payment.ExpenseId,
            _ => null
        };
        if (expenseId is { } currentExpenseId && currentExpenseId != Guid.Empty)
        {
            yield return currentExpenseId;
            yield break;
        }

        foreach (var values in new[] { change.NewValues, change.OldValues })
        {
            if (values.TryGetValue(nameof(ExpenseShare.ExpenseId), out var value) && value is not null)
            {
                yield return value;
            }
        }
    }

    private static IEnumerable<OperationReference> ExtractOperationReferences(AuditChange change)
    {
        switch (change.Entity)
        {
            case ExpenseShare share when share.MemberId != Guid.Empty:
                yield return new OperationReference("Participant", share.MemberId);
                yield break;
            case Payment payment:
                if (payment.FromMemberId != Guid.Empty)
                {
                    yield return new OperationReference("FromParticipant", payment.FromMemberId);
                }
                if (payment.ToMemberId != Guid.Empty)
                {
                    yield return new OperationReference("ToParticipant", payment.ToMemberId);
                }
                if (payment.CreatedByUserId != Guid.Empty)
                {
                    yield return new OperationReference("Author", payment.CreatedByUserId);
                }
                yield break;
            case Expense expense:
                if (expense.PayerMemberId != Guid.Empty)
                {
                    yield return new OperationReference("Payer", expense.PayerMemberId);
                }
                if (expense.CreatedByUserId != Guid.Empty)
                {
                    yield return new OperationReference("Author", expense.CreatedByUserId);
                }
                yield break;
        }
    }

    private static void AddContextValue(
        AuditChange change,
        string fieldName,
        object? value,
        bool onlyWhenMissing = false)
    {
        if (change.OldValues.Count > 0 && (!onlyWhenMissing || !change.OldValues.ContainsKey(fieldName)))
        {
            change.OldValues.TryAdd(fieldName, value);
        }

        if (change.NewValues.Count > 0 && (!onlyWhenMissing || !change.NewValues.ContainsKey(fieldName)))
        {
            change.NewValues.TryAdd(fieldName, value);
        }
    }

    private static string FormatUser(User user)
        => !string.IsNullOrWhiteSpace(user.DisplayName)
            ? user.DisplayName
            : !string.IsNullOrWhiteSpace(user.Username)
                ? $"@{user.Username}"
                : user.TelegramId.ToString();

    private static bool WasSoftDeleted(AuditChange change)
        => change.NewValues.TryGetValue(nameof(Expense.IsDeleted), out var value) && value is true;

    private sealed record OperationReference(string FieldName, Guid ReferenceId);
}
