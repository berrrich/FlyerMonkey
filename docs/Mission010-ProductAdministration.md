# Mission 010 Product Administration

## Read-only investigation of Products #200 and #219

The configured Azure SQL catalogue was inspected on 28 November 2026 using an ApplicationIntent=ReadOnly connection and SELECT statements. The comparison uses #200 as the source and #219 as a hypothetical destination pending a canonical-ID decision.

| Field | #200 | #219 |
| --- | --- | --- |
| Name | Australian Calypso® Mangoes | Australian Calypso® Mangos |
| Brand | Calypso | Australian |
| Variant, pack size and barcode | Blank or NULL in query output | Blank or NULL in query output |
| Legacy category | Produce | Produce |
| ProductCategories rows | 0 | 0 |
| Product publication | Published | Published |
| Original image reference | Australian-Calypso-Mangoes-20261110-160327-5de2d8f11fd54f6c9943291b00fb4dfe.jpg | Australian-Calypso-Mangos-20261125-153932-f80dbe9dff284582ace7b4ba1e3f2e72.jpg |
| ProviderListings | 0 | 0 |
| OfferPromotionTypes | 0 | 0 |

Both image references use the product-images/ prefix. The investigation compared SQL references. Blob availability and image equivalence remain unverified.

| Offer ID | Product | Retailer / location | Advertised price | Valid from | Valid to | Publication | Promo text |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 192 | 200 | Woolworths #1 / Woolworths Butler #3 | A$2.90 | 10 Nov 2026 | 17 Nov 2026 | Published | Fresh Special |
| 211 | 219 | Woolworths #1 / Woolworths Butler #3 | A$2.90 | 25 Nov 2026 | 2 Dec 2026 | Published | Blank |

The records are plausible duplicate product candidates with distinct offers. Confirm variety, pack or sell unit, brand and the underlying flyer references before choosing a canonical product. The preview proposes changing only Offer #192's ProductID to #219 in this direction. Offer #211 would remain on #219. Their validity windows do not overlap, and both offer IDs, dates, pricing, terms and publication flags should be retained independently. There are no category links or provider listings to move for this pair. The legacy Produce value and both image references require an explicit retention decision.

## Verified SQL relationships

Live SQL reported database-level VIEW DEFINITION. The inbound foreign keys below were enabled and trusted. Each uses NO_ACTION for updates and deletes.

| Foreign key | Child columns | Parent columns |
| --- | --- | --- |
| FK_Offers_Products | dbo.Offers.ProductID | dbo.Products.ID |
| FK_Offers_PublishedProduct | dbo.Offers (ProductID, RequiredProductPublication) | dbo.Products (ID, IsPublished) |
| FK_ProductCategories_Products | dbo.ProductCategories.ProductID | dbo.Products.ID |
| FK_ProductCategories_Categories | dbo.ProductCategories.CategoryID | dbo.Categories.ID |
| FK_ProviderListings_Product | dbo.ProviderListings.ProductID | dbo.Products.ID |
| FK_OfferPromotionTypes_Offers | dbo.OfferPromotionTypes.OfferID | dbo.Offers.ID |

Products has PK_Products on ID and UQ_Products_Publication on (ID, IsPublished). The publication migration requires RequiredProductPublication = 1 for a published offer and NULL for an unpublished offer. Repointing a published offer requires a published destination. The composite FK also blocks unpublishing a product with published offers.

ProductCategories uses PK_ProductCategories on (ProductID, CategoryID) and the filtered unique UX_ProductCategories_Primary on (ProductID) where IsPrimary = 1. Offers and ProviderListings are keyed by ID. OfferPromotionTypes uses PK_OfferPromotionTypes on (OfferID, PromotionTypeID), so retaining Offer IDs also retains these links. The live catalog check found zero triggers on those five SQL tables. Its scan for tables with columns named ProductID or OfferID identified only Offers, ProductCategories, ProviderListings and OfferPromotionTypes. Separate code and storage review is still required because an application reference can use a different field name or no SQL foreign key.

Related outbound constraints recorded in the prior production inventory are FK_Offers_Retailers (Offers.RetailerID to Retailers.ID), FK_Offers_RetailerLocations (Offers.RetailerLocationID to RetailerLocations.ID), FK_RetailerLocations_Retailers (RetailerLocations.RetailerID to Retailers.ID), FK_ProviderListings_Provider (ProviderListings.DeliveryProviderID to DeliveryProviders.ID), and FK_OfferPromotionTypes_Types (OfferPromotionTypes.PromotionTypeID to PromotionTypes.ID).

## Artwork and private customer dependencies

- The original image is referenced by Products.ImageBlobPath. Classic Crater artwork is a JPEG keyed by ProductID under CustomerCraterArt/classic-public. On the workspace host, neither ID had a Classic JPEG. Production artwork storage and availability remain unverified.
- Saved operator artwork uses ProductID in metadata keyed by ArtworkId and accompanies request, ownership and JPEG records. The workspace scan found no saved metadata matches for this pair. The checked-in approved-artwork manifest contains neither ID. Approved artwork is independently keyed by ProductID and validates the matching ArtworkId, metadata and JPEG hash. Resolve any live approval separately.
- Private artwork is scoped by the authenticated internal CustomerId GUID and ProductID. CustomerCraterStore uses CustomerCraterArt/{customerId:N}/{productId}/attempt.json, artwork.jpg and attempts/{ordinal}/metadata.json plus any per-attempt JPEG. Journals carry both keys and participate in account attempt and retest limits. The customer API resolves the active account before accessing its own records. These dependencies have no product FK in SQL.
- On the workspace host, #200 had one private product folder containing a current attempt journal, a current JPEG and one attempt-history directory. #219 had no private product folders. The preview reports aggregate folder counts for its API host. A local zero cannot establish zero across other hosts or backups. Moving the SQL offer would leave private records keyed to #200. Removing #200 or resolving customer access only through #219 can strand those records or change attempt accounting.

## Transactional approach for approval

1. Confirm product identity, choose the destination and approve the retained identity, category and public image/approval choices. Inventory every artwork store and any offline or imported product references. Agree on a source-ID compatibility strategy that preserves owner access and attempt limits. Prefer leaving the private histories under their original ProductID unless an owner-preserving migration and collision plan is separately approved.
2. Establish a restore point and capture the two products, exact child IDs, foreign keys, uniqueness rules and publication states. Re-read the approved snapshot under a serializable SQL transaction, lock product rows in ID order and protect the corresponding dependent ranges. Abort on drift, unknown dependencies, an incompatible destination publication state or failed row-count assertions.
3. Reassign the explicitly approved offers by exact OfferID and expected ProductID, preserving the full rows and publication flags. Reconcile category links by CategoryID with one approved primary. Resolve provider-listing collisions before reassignment. Verify the expected post-change row counts, source references and publication invariants within the transaction. Retain the source ID while the application compatibility and artwork plan requires it. Source retirement or deletion needs its own explicit approval and dependency checks.
4. SQL rollback cannot undo filesystem or Blob operations. Keep the original files and manifests available. If artwork changes are later approved, stage and verify copies and owner-scoped access first, then use separately auditable, idempotent changes with a recovery plan. Keep existing product bookmarks and customer artwork access working throughout.

The administrative editor enforces field limits, category membership and primary selection, and commits the identity and category assignments together. It retains legacy category text when the linked primary was untouched, including legacy-only records such as these two. Publication continues through the existing endpoints and database constraints. The preview uses read-only SQL and artwork inventory and cannot apply a merge.
