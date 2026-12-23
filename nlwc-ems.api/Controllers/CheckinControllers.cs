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

    /// <summary>The "not yet collected" list as CSV, with the same filters as the console. Audited; needs a reason.</summary>
    [HttpGet("onsite/export")]
    public async Task<IActionResult> ExportOnSite([FromQuery] Guid editionId, [FromQuery] DateOnly? day, [FromQuery] ParticipationMode? mode,
        [FromQuery] CustodyStatus? status, [FromQuery] string? q, [FromQuery] string? reason)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ValidationException(["Say why you are exporting this list (up to 500 characters)."], "reason_required");
        var flags = User.HasPermissionWithMfa(EmsPermissions.Health.Flags, editionId);
        var csv = await custodyService.ExportOnSiteAsync(editionId, day, mode, status, q, flags, reason);
        var file = $"not-yet-collected-{(day is { } d ? d.ToString("yyyyMMdd") : DateTime.UtcNow.ToString("yyyyMMdd-HHmm"))}.csv";
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", file);
    }

    [HttpGet("trends")]
    public async Task<ActionResult<ApiResponse<CheckinTrendsDto>>> Trends([FromQuery] Guid editionId)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        return Ok(ApiResponse<CheckinTrendsDto>.Ok(await custodyService.GetTrendsAsync(editionId)));
    }

    /// <summary>The approved campers of one room: side (Male or Female) and room 1–4. <c>at</c> is a day whose end to describe; omit for now.</summary>
    [HttpGet("rooms")]
    public async Task<ActionResult<ApiResponse<CampRoomListDto>>> Room([FromQuery] Guid editionId, [FromQuery] Gender gender, [FromQuery] int room, [FromQuery] DateOnly? at)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        var flags = User.HasPermissionWithMfa(EmsPermissions.Health.Flags, editionId);
        return Ok(ApiResponse<CampRoomListDto>.Ok(await custodyService.GetRoomAsync(editionId, gender, room, at, flags)));
    }

    /// <summary>The room's list as CSV: everyone approved for it, or with <c>inRoomOnly</c> only those in it. Audited; needs a reason.</summary>
    [HttpGet("rooms/export")]
    public async Task<IActionResult> ExportRoom([FromQuery] Guid editionId, [FromQuery] Gender gender, [FromQuery] int room, [FromQuery] DateOnly? at,
        [FromQuery] bool inRoomOnly, [FromQuery] string? reason)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Custody.Act, editionId)) return Denied(EmsPermissions.Custody.Act, editionId);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ValidationException(["Say why you are exporting this list (up to 500 characters)."], "reason_required");
        var flags = User.HasPermissionWithMfa(EmsPermissions.Health.Flags, editionId);
        var csv = await custodyService.ExportRoomAsync(editionId, gender, room, at, inRoomOnly, flags, reason);
        var file = $"camp-{gender.ToString().ToLowerInvariant()}-room{room}-{(at is { } d ? d.ToString("yyyyMMdd") : DateTime.UtcNow.ToString("yyyyMMdd-HHmm"))}.csv";
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", file);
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
