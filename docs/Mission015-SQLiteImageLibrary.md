# Mission 015 — SQLite Image Library Foundation

Implemented the additive schema and a read-only backfill preview from the [Mission 014 design](Mission014-ImageLibrary.md). The migration was tested on a disposable SQLite backup. The Reviewer and API have no integration with the new tables yet.

## Resulting schema

| Tables | Purpose and constraints |
|---|---|
| `ReviewerSchemaMigrations` | Records migration `015_001_ImageLibrary`. A repeat application fails on its migration key before creating library tables. The caller enables foreign keys, starts a write transaction, and rolls back any failure. |
| `Images`, `ImageLocations` | Stable image ID and unique namespaced source identity, lifecycle, hash, byte length, dimensions, media type and revision. Availability requires verified metadata. Locations are separate and indexed by image and locator digest. Hash lookup does not enforce unique content. |
| `ImageLibraryProducts`, `ProductImages` | Local product identity with optional unique Azure product mapping. Product-to-image links allow reuse and multiple images per product, with one active primary and soft removal. |
| `Classifications`, `ImageClassifications` | Controlled vocabulary and a many-to-many join with a composite key. |
| `FlyerPages`, `FlyerPageImages`, `ExtractionFlyerPages` | Stable page identity, typed page-image assignments and a link to existing extraction runs. |
| `ExtractionImageSubjects` | Stable local row subject with extraction and product FKs, optional current ordinal and legacy row fingerprint, and optional 64-bit Azure OfferID. |
| `ArtworkOwnership`, `ArtworkRightsClaims`, `ArtworkContributors` | Custody and access scope, separately recorded claims with evidence, and contributor attribution. A deferred FK requires custody at transaction commit. CI accepts only customer custody and owner-only visibility. |
| `ImageMatchCandidates` | Ordered image pair, method and model version, optional score and review state. A candidate is independent of existing product and image links. |
| `ImageSyncQueue` | Local outbox with device sequence, dependencies, operation hash, expected and remote revisions, retry timing and conflict state. No worker runs in this mission. |

[SQLite migration](../database/migrations/sqlite/015_001_ImageLibrary.sql)

### Rights, access and provenance

- **Rights holder** is an evidence-backed claim in `ArtworkRightsClaims`. An absent claim means rights are unresolved. A claim records evidence for review and grants no access.
- **Creator or operator** is optional attribution in `ArtworkContributors`. Generating or operating on an asset does not establish copyright ownership.
- **Customer access entitlement** is recorded separately as customer custody with owner-only visibility. Local data cannot authorize an API request. CI continues to use its existing authenticated account checks and private store.
- **Publication approval** remains in the existing curated allowlist. No local table or preview result can approve publication. A future server approval must bind the exact association and verified bytes.
- **Provenance** is represented by the source code, namespace and asset key. Classic Crater sidecars retain the original provenance. The preview emits safe metadata and excludes prompts.

## Backfill preview

```powershell
dotnet run --project tools/ReviewerImageLibrary -- DATA/FlyerMonkey.db DATA/ProductImages
```

The tool opens SQLite with read-only access and emits JSON to stdout. It walks stored extraction rows in ID and ordinal order and reads direct JSON sidecars in the Reviewer archive. It verifies JPEG bytes, dimensions and SHA-256 for in-scope references, and uses the namespaced artwork GUID when the sidecar and path agree. For path-only rows it uses a digest of the Windows basename as a provisional source key. It reports missing or corrupt bytes, mismatched IDs or hashes, malformed records and ambiguous associations. Unreferenced sidecars can appear in the report. Bare unreferenced JPEGs lack import evidence and remain outside the report.

The preview resolves direct JPEG children of the supplied local `ProductImages` directory. Paths outside that root remain unresolved, including private CI paths. It does not follow reparse points, read remote locations, or emit unresolved absolute paths. The output is inventory for a future import and makes no rights, access, approval or database changes. [Preview implementation](../tools/ReviewerImageLibrary/BackfillPreview.cs)

## Verification

```powershell
dotnet run --project tests/ReviewerImageLibrary.Checks -- DATA/FlyerMonkey.db
dotnet run --project tests/CustomerCrater.Checks --no-restore
```

| Run | Result |
|---|---|
| SQLite foundation | **29 checks passed.** The runner backed up the source using a read-only SQLite connection and applied DDL only to a fresh temp copy. Rollback removed all new DDL, repeat application was rejected, and legacy schema, extraction rows, JSON, sequence values, original SQLite version and seeded flyer status were preserved. Integrity and foreign-key checks passed. |
| Reviewer compatibility | The same run exercised actual `ExtractionSaveService` and `SqlCommitService` on the migrated copy. Draft save and restore, claim, acknowledgement and refusal to retry claimed or committed runs passed. This verified the SQLite side of Commit. Azure SQL and Blob portions were outside the test. |
| Relationships and privacy | The foundation checks exercised multiple images per product, reuse across products, multiple classifications, a page assignment, 64-bit offer mapping, match candidates and offline queue state. SQLite rejected CI reassignment to staff custody. **147 offline Customer Crater checks passed**, including anonymous preview denial and owner-only access. |
| Read-only preview | Two runs over the default source produced identical output with **138 verified extraction references**, **85 verified Classic Crater assets**, **70 verified legacy assets** and **zero archive issues**. Asset and reference totals measure different things because an asset can be shared or have only a sidecar. Before-and-after SHA-256 comparisons confirmed the source database and all **479 archive files** were unchanged. Synthetic cases covered missing or corrupt images, malformed sidecars, hash and ID mismatches, and private paths. |

[Foundation checks](../tests/ReviewerImageLibrary.Checks/Program.cs)

## Design issues for the next stage

- Old JSON rows lack durable subject IDs. An ordinal and snapshot fingerprint help detect a stale observation. Persist subject IDs through edits before applying any projection across row reordering.
- Legacy absolute paths outside the known archive root require an explicit mapping review. Basename keys are local and provisional. Before import or sync, register a stable archive namespace and decide how to version changed bytes at a reused locator. Promote only verified assets.
- The SQLite writer must keep foreign keys enabled and generate canonical UUIDs, fixed-width UTC timestamps and locator digests. The schema enforces relationship and shape constraints. Future writers must enforce identifier formats and revision sequencing.
- Decide how to adjudicate conflicting rights claims, record contributor identities and authorize publication before exposing any new route. Existing private CI storage remains authoritative for customer access. KI generation remains deferred.

The migration was not applied to the live Reviewer database. There were no Azure writes, deployments, Git operations, artwork changes or feature activations. Product Merge stayed disabled.
