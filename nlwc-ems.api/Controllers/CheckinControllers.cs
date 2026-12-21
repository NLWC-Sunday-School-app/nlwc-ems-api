using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using nlwc.ems.Core.Security;
using nlwc.ems.Dtos;

namespace nlwc.ems.Controllers;

/// <summary>
/// Child check-in and check-out, from the admin console only (ADR-0011). Custody levels are cumulative: <c>scan</c> searches and
/// checks children in; <c>act</c> also sees who may collect them and checks them out; <c>view</c> (supervisors) also releases a
/// child to an adult on no list and undoes a mistaken step.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/checkin")]
public class StaffCheckinController(ICustodyService custodyService) : ControllerBase
{
    private ObjectResult Denied(string code, Guid editionId)
        => StatusCode(StatusCodes.Status403Forbidden, ApiResponse.Fail("You do not have permission to do this.", User.DenialCode([code], editionId)));

    [HttpGet("roster")]
    public async Task<ActionResult<ApiResponse<CheckinRosterDto>>> Roster([FromQuery] Guid editionId, [FromQuery] DateOnly? day, [FromQuery] string? q)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Scan, editionId)) return Denied(EmsPermissions.Custody.Scan, editionId);
        return Ok(ApiResponse<CheckinRosterDto>.Ok(await custodyService.GetRosterAsync(editionId, day, q)));
    }

    [HttpGet("summary")]
    public async Task<ActionResult<ApiResponse<CheckinSummaryDto>>> Summary([FromQuery] Guid editionId, [FromQuery] DateOnly? day)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        return Ok(ApiResponse<CheckinSummaryDto>.Ok(await custodyService.GetSummaryAsync(editionId, day)));
    }

    [HttpGet("trends")]
    public async Task<ActionResult<ApiResponse<CheckinTrendsDto>>> Trends([FromQuery] Guid editionId)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        return Ok(ApiResponse<CheckinTrendsDto>.Ok(await custodyService.GetTrendsAsync(editionId)));
    }

    [HttpGet("{registrationId:guid}")]
    public async Task<ActionResult<ApiResponse<CheckinChildDto>>> Child(Guid registrationId, [FromQuery] DateOnly? day)
    {
        var editionId = await custodyService.GetEditionIdAsync(registrationId);
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        return Ok(ApiResponse<CheckinChildDto>.Ok(await custodyService.GetChildAsync(User.GetAccountId(), registrationId, day)));
    }

    [HttpPost("{registrationId:guid}/in")]
    public async Task<ActionResult<ApiResponse<CustodyActionResultDto>>> CheckIn(Guid registrationId, [FromBody] CheckInRequest request)
    {
        var editionId = await custodyService.GetEditionIdAsync(registrationId);
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Scan, editionId)) return Denied(EmsPermissions.Custody.Scan, editionId);
        return Ok(ApiResponse<CustodyActionResultDto>.Ok(await custodyService.CheckInAsync(User.GetPersonId(), registrationId, request), "Checked in."));
    }

    [HttpPost("{registrationId:guid}/out")]
    public async Task<ActionResult<ApiResponse<CustodyActionResultDto>>> CheckOut(Guid registrationId, [FromBody] CheckOutRequest request)
    {
        var editionId = await custodyService.GetEditionIdAsync(registrationId);
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        var supervisor = User.HasPermissionWithMfa(EmsPermissions.Custody.View, editionId);
        return Ok(ApiResponse<CustodyActionResultDto>.Ok(await custodyService.CheckOutAsync(User.GetPersonId(), registrationId, request, supervisor), "Checked out."));
    }

    [HttpPost("{registrationId:guid}/reverse")]
    public async Task<ActionResult<ApiResponse<CheckinRowDto>>> Reverse(Guid registrationId, [FromBody] ReverseCustodyRequest request)
    {
        var editionId = await custodyService.GetEditionIdAsync(registrationId);
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.View, editionId)) return Denied(EmsPermissions.Custody.View, editionId);
        return Ok(ApiResponse<CheckinRowDto>.Ok(await custodyService.ReverseAsync(User.GetPersonId(), registrationId, request), "Undone."));
    }
}
