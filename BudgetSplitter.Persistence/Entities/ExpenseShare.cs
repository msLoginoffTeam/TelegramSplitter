using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Persistence;

public class ExpenseShare
{
    public Guid MemberId { get; set; }
    public GroupMember Member { get; set; } = null!;
    public Guid GroupId { get; set; }

    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public Guid ExpenseId { get; set; }
    public Expense Expense { get; set; } = null!;

    public Guid? UserId { get; set; }
    public User? User { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    /// <summary>
    /// A visual settlement override. It never participates in group balance calculations.
    /// </summary>
    public bool IsManuallySettled { get; set; }
}
