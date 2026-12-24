namespace Persistence;

public sealed class PayoutBank
{
    public required string Key { get; set; }
    public required string Name { get; set; }
}

public sealed class Payout
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid? GroupId { get; set; }
    public required string BankKey { get; set; }
    public PayoutBank Bank { get; set; } = null!;
    public required string Value { get; set; }
}
