using System.Text.Json;
using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

internal static class RandomMenuWarmup
{
    // A standalone preview, never a real player or the live match inventory.
    internal static IReadOnlyList<Action> PreviewSteps(Func<RandomPlayerView?> createPreview)
    {
        RandomPlayerView? preview = null;
        return
        [
            () => preview = createPreview(),
            () =>
            {
                if (preview is not null) _ = Signature(preview, RandomDescriptionMode.Detailed, null);
            },
            () =>
            {
                if (preview is null) return;
                foreach (var card in preview.Offers)
                    _ = OfferPages(RandomMenuPresentation.OfferDescription(card, preview.Owned,
                        RandomDescriptionMode.Detailed), RandomDescriptionMode.Detailed);
            },
            () =>
            {
                if (preview is null) return;
                foreach (var card in preview.Owned)
                    _ = OwnedPreview(card.Description(RandomDescriptionMode.Detailed), RandomDescriptionMode.Detailed);
            }
        ];
    }

    internal static string Signature(RandomPlayerView data, RandomDescriptionMode descriptionMode, RandomOverviewStats? overviewStats)
        => JsonSerializer.Serialize(new { data, descriptionMode, overviewStats });

    internal static IReadOnlyList<RandomDescriptionPage> OfferPages(string description, RandomDescriptionMode mode)
        => RandomDescriptionRendering.Pages(description, mode != RandomDescriptionMode.Simple, 12, 7);

    internal static RandomDescriptionPage OwnedPreview(string description, RandomDescriptionMode mode)
        => RandomDescriptionRendering.Preview(RandomDescriptionRendering.Pages(description, mode != RandomDescriptionMode.Simple, 14, 4));
}
