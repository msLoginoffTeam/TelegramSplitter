using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Persistence;

public class Payment
{
    public Guid FromMemberId { get; set; }
    public GroupMember FromMember { get; set; } = null!;
    public Guid ToMemberId { get; set; }
    public GroupMember ToMember { get; set; } = null!;

    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public Guid GroupId { get; set; }
    public Group Group { get; set; } = null!;

    public Guid? FromUserId { get; set; }
    public User? FromUser { get; set; }

    public Guid? ToUserId { get; set; }
    public User? ToUser { get; set; }

    [Required]
    public Guid CreatedByUserId { get; set; }
    public User CreatedByUser { get; set; } = null!;

    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    [MaxLength(1000)]
    public string? Description { get; set; }

    public Guid? ExpenseId { get; set; }
    public Expense? Expense { get; set; }

    /// <summary>
    /// Deleted payments are retained for audit and a future restore flow, but excluded from normal queries.
    /// </summary>
    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    /// <summary>
    /// Set only when an active payment is hidden because its expense was deleted.
    /// A future expense restore can use this marker without reviving independently deleted payments.
    /// </summary>
    public Guid? DeletedWithExpenseId { get; set; }

    [Required]
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
