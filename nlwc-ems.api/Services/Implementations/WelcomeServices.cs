using Microsoft.Extensions.Options;
using nlwc.ems.Core.Models;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Services.Implementations;

public class WelcomeGuideService(IEditionDao editionDao, IEmailService email, IOptions<MailgunOptions> options, ILogger<WelcomeGuideService> logger) : IWelcomeGuideService
{
    public async Task SendAsync(string to, string givenName)
    {
        try
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var edition = (await editionDao.RetrievePublicAsync())
                .Where(e => e.RegistrationWindow == RegistrationWindow.Open && e.EndsOn >= today)
                .OrderBy(e => e.StartsOn).FirstOrDefault();
            if (edition is null)
            {
                logger.LogInformation("No event is open for registration; no welcome guide sent to {To}.", to);
                return;
            }

            var html = WelcomeGuideEmail.Render(givenName, new WelcomeGuideEdition(edition.Name, edition.Slug, edition.StartsOn, edition.EndsOn,
                edition.Venue?.Name, edition.Venue?.Address, edition.PickupWindowStart, edition.PickupWindowEnd, edition.CampMinAge, edition.CampMaxAge), options.Value.WebBaseUrl);
            await email.SendEmailAsync(new Mailer(to, givenName), null, WelcomeGuideEmail.Subject(edition.Name), html);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The welcome guide could not be sent to {To}.", to);
        }
    }
}
