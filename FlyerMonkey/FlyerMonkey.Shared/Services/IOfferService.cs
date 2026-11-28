using FlyerMonkey.Shared.Model;

namespace FlyerMonkey.Shared.Services;

public interface IOfferService
{
    async Task<OfferSummary?> GetOfferAsync(int id, CancellationToken cancellationToken = default) =>
        (await GetOffersAsync(cancellationToken)).FirstOrDefault(offer => offer.OfferID == id);

    Task<List<OfferSummary>> GetOffersAsync(
        CancellationToken cancellationToken = default);

    Task<List<OfferSummary>> GetCurrentOffersAsync(
        CancellationToken cancellationToken = default);

    Task<List<OfferSummary>> GetPreviousOffersAsync(
        CancellationToken cancellationToken = default);
}
