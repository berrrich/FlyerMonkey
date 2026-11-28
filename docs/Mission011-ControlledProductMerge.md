# Mission 011 Controlled Product Merge

Catalogue Admin compares both directions, recommends a destination, and requires a separate antiforgery-protected confirmation before submitting. The existing administrator policy, active SQL role check and no-store responses apply to the preview and write. Administrators can choose the opposite direction when the selected direction passes the same checks.

The recommendation prioritizes preserving access to published Classic or approved artwork, then private customer product histories, saved operator artwork, metadata completeness and publication. A lower ProductID breaks ties. No identity fields or image references are copied between products. A differing name or conflicting populated brand, variant, pack size or barcode blocks the merge and must be resolved separately.

## Transaction and retirement

- The review-only 015 migration adds dbo.ProductMerges, keyed by SourceProductID with a CanonicalProductID FK. Both reference dbo.Products.ID. The record includes UTC time and the acting administrator's tenant and subject. Source products remain in the admin catalogue with their canonical link. Database triggers reject publishing a retired source and assigning any offer to it.
- The API recalculates confirmation against the current preview. The SQL transaction locks both products in ID order, verifies the SQL dependency inventory and preview state again, and rejects merge chains or reused retired IDs. Same-direction retries return success without creating another audit record. SQL errors roll back the transaction.
- The transaction moves offers by updating only ProductID. It checks the reassignment count and verifies the resulting offer rows. Offer IDs, dates, prices, retailer references, promotion links and publication flags are preserved. Published source offers require an already-published destination.
- Existing destination category links and its primary selection stay in place. The merge adds missing active source links as secondary and retains all source links. A source-only inactive category blocks the operation.
- The source is unpublished only after its offers have moved. Public catalogue routes then hide it. No product, offer, artwork or category history is hard-deleted. Public links to the old Product Detail follow the existing unpublished behavior. Catalogue Admin retains the source and links to the destination.
- Original image references, operator artwork and private customer history stay under their existing IDs. The private attempt and image endpoints retain owner-scoped access at the source ID because they read by CustomerId and the original ProductID. No alias redirects private reads, moves ownership, or resets attempt limits. The preview shows only aggregate private folder counts.

## Activation prerequisites

The merge is disabled by default and the migration has a review guard. Live activation requires separate approval for the target database and for operational preflight. Apply the publication migration first. Verify that the API identity can see the dependency metadata and enumerate the relevant operator, approved, Classic and private artwork storage. Confirm which hosts and backups hold authoritative artwork, and verify any references outside SQL or under differently named columns. Pause Classic generation on all writers, wait for active writes to finish, and prevent publication manifest changes during the merge window. The write path returns a blocker for unavailable artwork inventory, source public artwork, unresolved provider listings, unclassified SQL references, and unsafe publication or retirement states. External hosts and files are outside the SQL transaction.

Products #200 and #219 remain read-only for this workflow, in either direction. Their Mission 010 investigation documents the differing identity values, independent offers and private artwork found for #200. The guard on these IDs would require a separately approved change. Suspected-duplicate tracking and intelligent product/image matching remain backlog items.

Verification uses generated LocalDB fixture records and isolated temporary artwork, including the customer artwork HTTP route. No production schema, catalogue or artwork writes are part of these checks.
