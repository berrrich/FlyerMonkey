using FlyerMonkey.Shared.Model;

namespace FlyerMonkey.Shared.Services;

public interface IOfferRepository
{
    async Task<OfferSummary?> GetOfferSummaryAsync(int id, CancellationToken cancellationToken = default) =>
        (await GetOfferSummariesAsync(cancellationToken)).SingleOrDefault(offer => offer.OfferID == id);

    Task<List<OfferSummary>> GetOfferSummariesAsync(
        CancellationToken cancellationToken = default);

    Task<List<OfferSummary>> GetCurrentOfferSummariesAsync(
        CancellationToken cancellationToken = default);

    Task<List<OfferSummary>> GetPreviousOfferSummariesAsync(
        CancellationToken cancellationToken = default);
}
