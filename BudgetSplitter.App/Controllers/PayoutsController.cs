using BudgetSplitter.App.Authorization;
using BudgetSplitter.App.Services;
using BudgetSplitter.Common.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Controllers;

[ApiController, Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PayoutsController(PayoutService payouts, ICurrentUserService current, AppDbContext db) : ControllerBase
{
    private const string Mine = "api/payouts/me";
    private const string Group = "api/groups/{groupId:guid}/payouts";

    [HttpGet("api/payouts/banks")]
    public Task<List<string>> Banks() => db.PayoutBanks.OrderBy(x => x.Name).Select(x => x.Name).ToListAsync();

    [HttpGet(Mine)]
    public async Task<List<PayoutDetails>> Personal() =>
        await payouts.Read((await current.GetRequiredUserAsync()).Id, null);

    [HttpGet(Group), RequireGroupPermission(GroupPermission.ViewGroup)]
    public async Task<List<PayoutDetails>> Members(Guid groupId) =>
        await payouts.Read((await current.GetRequiredUserAsync()).Id, groupId);

    [HttpPut(Mine)]
    public Task<IActionResult> Update(PayoutRequest input) => Save(null, input);

    [HttpPut(Group + "/me"), RequireGroupPermission(GroupPermission.ViewGroup)]
    public Task<IActionResult> UpdateMember(Guid groupId, PayoutRequest input) => Save(groupId, input);

    private async Task<IActionResult> Save(Guid? groupId, PayoutRequest input)
    {
        if (input.Bank.Length > 100 || input.Value.Length > 1024) return BadRequest();
        try
        {
            await payouts.Save((await current.GetRequiredUserAsync()).Id, groupId, input);
            return Ok();
        }
        catch (FormatException e) { return BadRequest(new { message = e.Message }); }
    }

    [HttpDelete(Mine)]
    public Task<IActionResult> Delete() => Clear(null);

    [HttpDelete(Group + "/me"), RequireGroupPermission(GroupPermission.ViewGroup)]
    public Task<IActionResult> Inherit(Guid groupId) => Clear(groupId);

    private async Task<IActionResult> Clear(Guid? groupId)
    {
        await payouts.Clear((await current.GetRequiredUserAsync()).Id, groupId);
        return Ok();
    }
}
