using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using nlwc.ems.Core.Models;
using nlwc.ems.Core.Security;
using nlwc.ems.Dtos;

namespace nlwc.ems.Controllers;

/// <summary>Who people are: search, relatives, registrations, look-alikes and spouse links. Church-wide, so the permission is not edition-scoped.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/person")]
public class StaffPeopleController(IStaffPeopleService peopleService) : ControllerBase
{
    private const int MaxPageSize = 100;

    private ObjectResult Denied(string code)
        => StatusCode(StatusCodes.Status403Forbidden, ApiResponse.Fail("You do not have permission to do this.", User.DenialCode([code])));

    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagerEntity<StaffPersonSummaryDto>>>> Search([FromQuery] string? q, [FromQuery] int page = 0, [FromQuery] int max = 25)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.View)) return Denied(EmsPermissions.People.View);
        return Ok(ApiResponse<PagerEntity<StaffPersonSummaryDto>>.Ok(await peopleService.SearchAsync(q, Math.Max(page, 0), Math.Clamp(max, 1, MaxPageSize))));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<StaffPersonDetailDto>>> Detail(Guid id)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.View)) return Denied(EmsPermissions.People.View);
        return Ok(ApiResponse<StaffPersonDetailDto>.Ok(await peopleService.GetDetailAsync(id, includeContacts: User.HasPermissionWithMfa(EmsPermissions.People.Edit))));
    }

    [HttpGet("duplicates")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DuplicatePairDto>>>> Duplicates()
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.View)) return Denied(EmsPermissions.People.View);
        return Ok(ApiResponse<IReadOnlyList<DuplicatePairDto>>.Ok(await peopleService.GetDuplicatesAsync()));
    }

    /// <summary>"These two are different people." Nothing is merged; the pair just stops being offered.</summary>
    [HttpPost("duplicates/dismiss")]
    public async Task<ActionResult<ApiResponse>> Dismiss([FromBody] DismissDuplicateRequest request)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.Edit)) return Denied(EmsPermissions.People.Edit);
        await peopleService.DismissDuplicateAsync(User.GetPersonId(), request.PersonAId!.Value, request.PersonBId!.Value, request.Reason);
        return Ok(ApiResponse.Ok("Marked as different people."));
    }

    /// <summary>"These two are the same person." Church-wide and hard to undo, so it needs <c>people:merge</c>, which only Super Admin holds.</summary>
    [HttpPost("duplicates/merge")]
    public async Task<ActionResult<ApiResponse<MergePeopleResultDto>>> Merge([FromBody] MergePeopleRequest request)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.Merge)) return Denied(EmsPermissions.People.Merge);
        var result = await peopleService.MergeAsync(User.GetPersonId(), request.SurvivorPersonId!.Value, request.MergedPersonId!.Value, request.Reason);
        return Ok(ApiResponse<MergePeopleResultDto>.Ok(result, "Records merged."));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<StaffUpdatePersonResultDto>>> Update(Guid id, [FromBody] StaffUpdatePersonRequest request)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.Edit)) return Denied(EmsPermissions.People.Edit);
        var result = await peopleService.UpdateAsync(User.GetPersonId(), id, request, User.HasPermissionWithMfa(EmsPermissions.Staff.Edit));
        return Ok(ApiResponse<StaffUpdatePersonResultDto>.Ok(result, "Details saved."));
    }

    [HttpPost("{id:guid}/spouse")]
    public async Task<ActionResult<ApiResponse>> Pair(Guid id, [FromBody] PairSpouseRequest request)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.Edit)) return Denied(EmsPermissions.People.Edit);
        await peopleService.PairSpousesAsync(User.GetPersonId(), id, request.SpousePersonId!.Value, request.Reason);
        return Ok(ApiResponse.Ok("Spouses paired."));
    }

    [HttpPost("{id:guid}/spouse/remove")]
    public async Task<ActionResult<ApiResponse>> Unpair(Guid id, [FromBody] ReasonRequest request)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.People.Edit)) return Denied(EmsPermissions.People.Edit);
        await peopleService.UnpairSpousesAsync(User.GetPersonId(), id, request.Reason);
        return Ok(ApiResponse.Ok("Spouse link removed."));
    }
}

/// <summary>Camp is a request a person decides on. The system never approves or assigns anything by itself.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/camp")]
public class StaffCampController(ICampReviewService campService, IStaffRegistrationService registrationService) : ControllerBase
{
    private const int MaxPageSize = 100;

    private ObjectResult Denied(string code, Guid editionId)
        => StatusCode(StatusCodes.Status403Forbidden, ApiResponse.Fail("You do not have permission to do this.", User.DenialCode([code], editionId)));

    [HttpGet]
    public async Task<ActionResult<ApiResponse<CampQueueDto>>> Queue([FromQuery] Guid editionId, [FromQuery] string? q, [FromQuery] int page = 0, [FromQuery] int max = 25)
    {
        if (!User.HasPermissionWithMfa(EmsPermissions.Registrations.View, editionId)) return Denied(EmsPermissions.Registrations.View, editionId);
        return Ok(ApiResponse<CampQueueDto>.Ok(await campService.GetQueueAsync(editionId, User.HasPermissionWithMfa(EmsPermissions.Health.Flags, editionId),
            Math.Max(page, 0), Math.Clamp(max, 1, MaxPageSize), q)));
    }

    [HttpPost("{registrationId:guid}/decision")]
    public async Task<ActionResult<ApiResponse<CampDecisionResultDto>>> Decide(Guid registrationId, [FromBody] CampDecisionRequest request)
    {
        var editionId = await registrationService.GetEditionIdAsync(registrationId);
        if (!User.HasPermissionWithMfa(EmsPermissions.Registrations.Edit, editionId)) return Denied(EmsPermissions.Registrations.Edit, editionId);
        var emailMessage = await campService.DecideAsync(User.GetPersonId(), registrationId, request.Decision!.Value, request.Reason);
        return Ok(ApiResponse<CampDecisionResultDto>.Ok(new CampDecisionResultDto { EmailMessage = emailMessage }, "Decision recorded."));
    }

    [HttpPost("decisions")]
    public async Task<ActionResult<ApiResponse<CampBulkDecisionResultDto>>> DecideMany([FromBody] CampBulkDecisionRequest request)
    {
        var editionId = request.EditionId!.Value;
        if (!User.HasPermissionWithMfa(EmsPermissions.Registrations.Edit, editionId)) return Denied(EmsPermissions.Registrations.Edit, editionId);
        var result = await campService.DecideManyAsync(User.GetPersonId(), editionId, request.RegistrationIds, request.Decision!.Value, request.Reason);
        return Ok(ApiResponse<CampBulkDecisionResultDto>.Ok(result, "Decisions recorded."));
    }

    /// <summary>Sends the approval email again to the families of approved requests. Needs <c>registrations:edit</c> and a reason.</summary>
    [HttpPost("approval-emails")]
    public async Task<ActionResult<ApiResponse<CampResendResultDto>>> ResendApprovalEmails([FromBody] CampResendRequest request)
    {
        var editionId = request.EditionId!.Value;
        if (!User.HasPermissionWithMfa(EmsPermissions.Registrations.Edit, editionId)) return Denied(EmsPermissions.Registrations.Edit, editionId);
        var result = await campService.ResendApprovalEmailsAsync(User.GetPersonId(), editionId, request.RegistrationIds, request.Reason);
        return Ok(ApiResponse<CampResendResultDto>.Ok(result, "Done."));
    }
}
