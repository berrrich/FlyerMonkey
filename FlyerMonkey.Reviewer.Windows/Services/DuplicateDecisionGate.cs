using System.Security.Cryptography;
using System.Text.Json;
using FlyerMonkey.Reviewer.Windows.Models;
using FlyerMonkey.Shared.Model;
using SQLServerConnection.Data;

namespace FlyerMonkey.Reviewer.Windows.Services;

public enum MatchLookup { Unchecked, Checking, Current, Unavailable }
public enum MatchBadge { Neutral, Pending, Confirmed, Warning }
public enum ClassicCraterAction { Resolve, Reuse, Generate, Recheck }

public sealed record ReviewedOffer(ExtractedProduct Card, Product Product, Offer Offer, int? ProductID, int? OfferID)
{
    public async Task PersistAsync(Func<Product, Task<int>> addProduct, Func<Offer, Task<int>> addOffer)
    {
        if (OfferID.HasValue)
            return;
        Offer.ProductID = ProductID ?? await addProduct(Product);
        await addOffer(Offer);
    }
}

public static class DuplicateDecisionGate
{
    public static ClassicCraterAction ClassicAction(ExtractedProduct card)
    {
        if (card.CatalogueLookup != MatchLookup.Current)
            return ClassicCraterAction.Recheck;
        var decision = card.CatalogueReview;
        if (decision?.AppliesTo(card) != true)
            return ClassicCraterAction.Resolve;
        if (card.OfferReview == OfferReviewChoice.ReviewLater ||
            (decision.Choice == ProductReviewChoice.ReuseExisting &&
             card.OfferReview is null && card.SimilarOffers.Any(offer => offer.CanReuse)))
            return ClassicCraterAction.Resolve;
        return decision.Choice switch
        {
            ProductReviewChoice.KeepSeparate => ClassicCraterAction.Generate,
            ProductReviewChoice.ReuseExisting when card.CatalogueCandidates.Any(candidate =>
                candidate.CanReuse && (candidate with { Relationship = decision.Target?.Relationship ?? candidate.Relationship }) == decision.Target)
                => ClassicCraterAction.Reuse,
            ProductReviewChoice.ReuseExisting => ClassicCraterAction.Recheck,
            _ => ClassicCraterAction.Resolve
        };
    }

    public static string OfferContext(Offer offer) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(offer)));

    // Run against the locked Commit snapshot before claiming the draft or writing anything.
    public static async Task<List<ReviewedOffer>> PlanAsync(IEnumerable<ExtractedProduct> cards,
        IReadOnlyList<Product> catalogue, Func<ExtractedProduct, Offer> createOffer, Func<int, Task<List<Offer>>> readOffers)
    {
        var plans = new List<ReviewedOffer>();
        var provisional = new List<Product>();
        var offersByProduct = new Dictionary<int, List<Offer>>();
        foreach (var card in cards)
        {
            var product = card.ToCatalogueProduct();
            var decision = card.CatalogueReview;
            var choice = decision?.Choice ?? ProductReviewChoice.Automatic;
            if (choice == ProductReviewChoice.ReviewLater)
                throw Block(card, "resolve the deferred product decision.");
            if (choice != ProductReviewChoice.Automatic && decision?.AppliesTo(card) != true)
                throw Block(card, "the product decision is stale. Check catalogue matches again.");
            var match = ProductIdentity.Match(product, catalogue, choice, decision?.Target);
            if (choice == ProductReviewChoice.ReuseExisting && match.ReuseId is null)
                throw Block(card, "the selected ProductID is no longer a valid match.");
            if (choice == ProductReviewChoice.Automatic &&
                ProductIdentity.FindCandidates(product, catalogue.Concat(provisional)).Any(candidate =>
                    candidate.Relationship == ProductRelationship.LikelyDuplicate))
                throw Block(card, "resolve the likely product duplicate, including any earlier card in this batch.");

            var offer = createOffer(card);
            int? offerId = null;
            if (card.OfferReview == OfferReviewChoice.ReviewLater)
                throw Block(card, "resolve the deferred offer decision.");
            if (match.ReuseId is int productId)
            {
                offer.ProductID = productId;
                if (!offersByProduct.TryGetValue(productId, out var existing))
                    offersByProduct.Add(productId, existing = await readOffers(productId));
                if (card.OfferReview is not null && card.ConfirmedOfferContext != OfferContext(offer))
                    throw Block(card, "the offer decision is stale. Check similar offers again.");
                if (card.OfferReview == OfferReviewChoice.ReuseExisting)
                {
                    offerId = OfferIdentity.ConfirmedReuse(offer, existing.Where(item => item.ID > 0), card.ConfirmedOfferID);
                    if (offerId is null)
                        throw Block(card, "the selected OfferID is no longer equivalent.");
                }
                else if (card.OfferReview != OfferReviewChoice.KeepDistinct &&
                    OfferIdentity.Candidates(offer, existing).Any(candidate => candidate.CanReuse))
                    throw Block(card, "resolve the likely offer duplicate.");
                if (offerId is null)
                    existing.Add(offer);
            }
            else
            {
                if (card.OfferReview == OfferReviewChoice.ReuseExisting)
                    throw Block(card, "offer reuse requires an existing ProductID.");
                provisional.Add(product);
            }
            plans.Add(new(card, product, offer, match.ReuseId, offerId));
        }
        return plans;
    }

    private static InvalidOperationException Block(ExtractedProduct card, string reason) =>
        new DuplicateDecisionException($"{card.ProductName}: {reason}");
}

public sealed class DuplicateDecisionException(string message) : InvalidOperationException(message);
