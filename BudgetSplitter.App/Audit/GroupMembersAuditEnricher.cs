using AuditLogLens.Enrichment;
using AuditLogLens.Changes;
using AuditLogLens.Enrichment.Context;
using Persistence;

namespace BudgetSplitter.App.Audit;

public sealed class GroupMembersAuditEnricher : AuditEntityEnricherBase
{
    public override bool CanHandle(Type entityType) => entityType == typeof(Group);

    protected override Task AfterMergeChangeAsync(
        AuditEnrichmentContext context, AuditChange change, CancellationToken cancellationToken = default)
    {
        if (change.Entity is Group group && change.State == AuditChangeState.Added)
            change.NewValues.TryAdd("Members", group.Members.Select(m => m.Label).ToArray());
        return Task.CompletedTask;
    }
}
