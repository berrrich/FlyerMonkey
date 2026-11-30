# Mission 014 — Unified Image Library Foundation

## 1. Current schema and workflows

### Reviewer SQLite

Read-only inspection of the Windows Reviewer's default `DATA/FlyerMonkey.db` found `user_version = 0`, 24 committed extraction runs and zero flyer-status rows. The two application tables are listed below. SQLite also maintains `sqlite_sequence`. The counts describe this file only.

| Table | Observed definition |
|---|---|
| `ExtractionRuns` | `ID INTEGER PRIMARY KEY AUTOINCREMENT`, nullable `Retailer, FlyerFileName, PageFileName TEXT`, nullable `PageNumber, ProductCount INTEGER`, `ExtractedJson TEXT NOT NULL`, nullable `ValidFrom, ValidTo TEXT`, `Status TEXT NOT NULL DEFAULT 'Saved'`, nullable `CommittedUtc TEXT`, `SavedUtc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP` |
| `ReviewerFlyerStatus` | `FlyerIdentity TEXT PRIMARY KEY`, `IsComplete INTEGER NOT NULL`, `UpdatedUtc TEXT NOT NULL` |

The Windows services create these tables on demand. There is no image, offer, product or flyer-page table in the inspected database. `ExtractedJson` stores an array of extracted product rows with identifiers used in review decisions, product details, offer prices and promotions, flyer dates, one `ImageFilePath` and an optional `ArtworkId` per row. A JSON row has no durable local product key. Split page files are discovered under `DATA/Flyers/Split`. Reviewer completion and extraction commit are independent. [Extraction save](../FlyerMonkey.Reviewer.Windows/Services/ExtractionSaveService.cs) · [Extracted product model](../FlyerMonkey.Reviewer.Windows/Models/ExtractedProduct.cs) · [Flyer status](../FlyerMonkey.Reviewer.Windows/Services/FlyerStatusService.cs)

### Azure SQL

The configured connection failed before the read-only catalogue query ran. This inventory comes from repository DDL, runtime queries and recorded operator verification. Confirm the complete live column, constraint and index inventory before drafting executable Azure DDL.

| Entity | Repository evidence |
|---|---|
| `dbo.Products` | `ID int IDENTITY` PK. `Name nvarchar(250)` required. Nullable `Brand nvarchar(100)`, `Variant nvarchar(150)`, `PackSizeText nvarchar(100)`, `Barcode nvarchar(50)`, `Category nvarchar(100)` and `ImageBlobPath nvarchar(500)`. `CreatedUtc` and nullable `UpdatedUtc` are `datetime2`. Runtime also writes structured categories. |
| `dbo.Offers` | `ID bigint IDENTITY` PK, required `ProductID int` and `RetailerID int` FKs, optional `RetailerLocationID int` FK. Price, savings and date fields are independent of images. `SourceType nvarchar(50)`, `SourceDescription nvarchar(250)`, nullable `FlyerPageNumber int` and `FlyerImageBlobPath nvarchar(500)` provide source evidence. Locations belong to retailers. |
| `dbo.Customers` | `CustomerId uniqueidentifier` PK, unique `(ExternalTenantId, ExternalUserId)`, `Status`, `CraterEnabled`, UTC timestamps. 013B adds nullable `UserId` FK with a filtered unique index. |
| `dbo.Users`, `Roles`, `UserRoles` | `Users.UserId uniqueidentifier` PK with unique external identity pair, status, optional display fields and UTC timestamps. `Roles.RoleId smallint IDENTITY` PK with unique name. `UserRoles` uses composite PK and FKs. 013C records operator confirmation that 013B was deployed and verified. 013C assignments still require live verification. A user role and a customer ownership key serve different purposes. |
| Publication and artwork | Catalogue-publication DDL proposes `Products.IsPublished`, `Offers.IsPublished`, and an offer-to-published-product constraint. API product-publication code references these fields. Existing artwork relationships are implemented through product paths, storage metadata, account-scoped files and the curated approval manifest. No relational artwork or flyer-page table is established by the inspected baseline. |

[Catalogue baseline](../SQLScripts/Chatty1_FM.sql) · [Customers](../database/migrations/011A_001_Customers.sql) · [Users and roles](../database/migrations/013B_001_UserRoles.review.sql) · [013C evidence](mission013c-user-accounts-and-roles.md) · [Publication proposal](../database/migrations/014_001_CataloguePublication.review.sql)

### Image paths, provenance and privacy

| Workflow | Current behavior |
|---|---|
| Reviewer catalogue artwork | The Windows Reviewer label currently reads “Crater It!”. The archive writes JPEGs under `DATA/ProductImages`, with a descriptive filename, UTC timestamp and GUID. `provenance/{ArtworkId}.json` records the source path, product snapshot, prompt, origin/generator, creation time and SHA-256. Append-only events record generation and association changes. Detach clears the working row reference and preserves the file. Older GUID-only JPEGs or path-only rows can lack trustworthy provenance. |
| Product catalogue | Reviewer uploads a local image basename into the `product-images` container for a newly inserted product, with overwrite enabled. Product reads resolve the canonical `ImageBlobPath`. The basename convention can collide, and the existing locator can refer to changing bytes. |
| CI customer artwork | Customer storage uses `DATA/CustomerCraterArt/{CustomerId:N}/{ProductID}/` with `attempt.json`, numbered attempt directories, metadata and JPEGs, and a latest product JPEG. A customer lease and a UTC daily quota govern generation. History tracks pending, generating, completed, failed and unknown outcomes, repeats/retests and prompts. Owner resolution uses the authenticated customer account and configured pilot access. Capturing a product association does not confer viewing rights. |
| Operator/development creative artwork | The separate `ICraterArtworkStore` uses `DATA/CraterArt/{ArtworkId:N}/` or private `crater-artwork` Blob objects under `artwork/{ArtworkId:N}/`. The JPEG and metadata retain request/artwork IDs, product snapshot, preset and request fingerprint. This history does not establish a customer owner. The API also has a separate `classic-public/{ProductID}.jpg` helper under the customer artwork root. Its mutable latest JPEG is a separate source from the Reviewer archive. |
| Curated approval | The checked-in `approved-artwork.json` is a versioned deployment allowlist for exact ProductID, ArtworkId, SHA-256, length, preset, provenance, approver and UTC timestamp. The reader checks private metadata and JPEG bytes and serves through a dedicated route. The checked-in entry describes a curated operator artwork. Deployment settings were not verified. |
| KI | A repository search found no identifiable Kaiju It implementation, owner model or history store. Reserve a separate source code and defer import and access rules until its authoritative records are identified. |

[Reviewer archive](../FlyerMonkey.Reviewer.Windows/Services/ArtworkArchive.cs) · [Blob upload](../FlyerMonkey.Reviewer.Windows/Services/ProductImageUploadService.cs) · [CI store](../FlyerMonkey.Api/Services/CustomerCraterStore.cs) · [CI access](../FlyerMonkey.Api/Controllers/CustomerCraterController.cs) · [Operator artwork storage](CraterArtPersistence.md) · [Curated approval](ApprovedArtworkPublication.md)

### Save and Commit

**Save** sanitizes and serializes the rows to SQLite. It updates a selected saved run or the latest saved run for the retailer, flyer and page, or creates a draft if the page is eligible. Dates and review decisions travel with the JSON. A committed or claimed run is unavailable for normal editing.

**Commit** validates the reviewed batch and confirmed dates, asks for confirmation, refreshes saved JSON, then claims `Saved → Committing`. It resolves retailer/location and rechecks catalogue and offer matching in an Azure SQL batch. A new product can upload its image before product/offer SQL commits. The reuse path leaves the existing product's canonical image alone. Once SQL commits, SQLite acknowledges `Committed` with a timestamp. Ambiguous outcomes require reconciliation before retry. Blob upload and SQLite acknowledgement sit outside the SQL transaction, so SQL rollback can leave an uploaded blob, and a lost acknowledgement can leave a claimed run. [Reviewer handlers](../FlyerMonkey.Reviewer.Windows/MainWindow.xaml.cs) · [Claim and acknowledgement](../FlyerMonkey.Reviewer.Windows/Services/SqlCommitService.cs) · [SQL batch](../SQLServerConnection/Data/ReviewerSqlBatch.cs)

## 2. Proposed table definitions

These are declarative migration specifications. Every column is required unless marked `?`. PK and FK columns use the referenced key type. Use restrictive foreign keys and soft retirement where history needs to survive. The server accepts client-generated UUIDs for shared records.

| Logical type | SQLite | Azure SQL |
|---|---|---|
| UUID | `TEXT`, canonical lowercase hyphenated UUID, binary collation | `uniqueidentifier` |
| Code / key / locator | `TEXT`, CHECK lengths and case-sensitive equality where significant | `nvarchar(n)`, binary collation for exact keys and storage object names |
| SHA-256 | `BLOB`, CHECK 32 bytes | `varbinary(32)`, CHECK 32 bytes |
| UTC | `TEXT`, canonical fixed-width UTC ISO 8601 | `datetime2(7)`, UTC |
| Count / rank / score | `INTEGER` | `int`, or `bigint` for byte counts, revisions and sequences |

| Shared table | Columns and constraints |
|---|---|
| `Images` | `ImageID UUID PK`, `SourceCode code(32)`, `SourceNamespace key(128)`, `SourceAssetKey key(256)`, `Sha256?`, `ByteLength?`, `PixelWidth?`, `PixelHeight?`, `MediaType code(64)?`, `Lifecycle code(16)`, `CreatedUtc`, `Revision`. Unique source namespace and asset key. Sources include legacy reference, flyer scan, Classic Crater, CI and KI, with separate namespaces for operator pilot and legacy API outputs. Lifecycle is `Unverified, Available, Missing, Retired`. Require paired positive dimensions, positive length if supplied, and verified metadata before availability. Replacing bytes creates a new ImageID. |
| `ImageLocations` | `LocationID UUID PK`, `ImageID FK`, `StorageNamespace key(128)`, `ObjectKey locator(1024)`, `ObjectVersion key(128)?`, `VerifiedUtc?`, `RetiredUtc?`. Local roots resolve on the device. Azure stores only server-known storage scope and object locator. Use an indexed SHA-256 of the canonical namespace/key/version tuple for uniqueness within an image and compare the original tuple on collision. A mutable legacy path can be observed under multiple image versions. |
| `ArtworkOwnership` | `ImageID PK/FK`, `Custody code(16)`, `Visibility code(16)`, `CustomerId UUID?`, `AdminUserId UUID?`, `RecordedUtc`. Customer custody requires only CustomerId and `OwnerOnly`. Administrator custody requires only AdminUserId and `StaffOnly`. Catalogue and unresolved custody require neither ID and start `StaffOnly` in the library. Require this row in the same transaction as image creation and deny reads without it. Azure FKs use existing Customers and Users. SQLite stores only authorized opaque IDs and never grants rights from its cache. |
| `ProductImages` | `ProductImageID UUID PK`, `ProductKey FK`, `ImageID FK`, `Role code(24)`, `SortOrder`, `CreatedUtc`, `RemovedUtc?`, `Revision`. Roles include `Primary, Alternate, CreativeReference`. Unique active product/image/role and one active primary per product via partial/filtered unique indexes. An image can serve multiple products. A creative reference carries no publication right. |
| `Classifications`, `ImageClassifications` | Controlled vocabulary `Classifications(Code code(64) PK, DisplayName text(128))`. Link `ImageClassifications(ImageID FK, Code FK, AssignedUtc)` with composite PK. Classifications carry no permissions. |
| `FlyerPages`, `FlyerPageImages` | `FlyerPages(PageID UUID PK, SourceNamespace key(128), SourcePageKey key(256), PageNumber?, Revision)`, unique source key within namespace. `FlyerPageImages(PageImageID UUID PK, PageID FK, ImageID FK, Role code(24), SortOrder, CreatedUtc, RemovedUtc?, Revision)`. Unique active page/image/role. Roles distinguish full scan from page illustration or crop. |
| `ImageMatchCandidates` | `CandidateID UUID PK`, two `Images` FKs, `Method code(32)`, `ModelVersion key(128)`, `ScoreBps?` constrained to 0–10000, `State code(16)`, `CreatedUtc`, `DecidedUtc?`, `DecidedByUserId UUID?`. States `Pending, Accepted, Rejected, Superseded`. Disallow self-pairs. Canonicalize pair order in the service using lowercase UUID strings before enforcing unique pair/method/model. Decisions leave both images and their assignments intact. |

Index image SHA-256 for candidate lookup without a global uniqueness constraint. Add reverse indexes on `ProductImages(ImageID)`, `FlyerPageImages(ImageID)`, `ImageClassifications(Code)`, and both candidate endpoints with state. Index ownership by `CustomerId` and `AdminUserId`. Validate code sets and nonnegative ranks and revisions. Track prompts, provider identifiers and generation history in their authoritative workflow stores. Import only an opaque lineage key and safe source attributes into the library.

| Platform-specific table or binding | Definition |
|---|---|
| SQLite `ImageLibraryProducts` | `LocalProductID UUID PK`, `AzureProductID INTEGER?` with filtered unique index for mapped catalogue identities. `ProductImages.ProductKey` references `LocalProductID`. Multiple extracted observations can be linked to one mapped catalogue product. Resolve provisional product keys transactionally after confirmed matching, preserving their extraction history and marking duplicate active links once remapped. |
| SQLite `ExtractionImageSubjects` | `SubjectID UUID PK`, `ExtractionRunID INTEGER FK → ExtractionRuns.ID`, `LocalProductID UUID FK`, `CurrentOrdinal INTEGER?`, `LegacyRowFingerprint SHA-256?`, `AzureOfferID INTEGER?`. Unique current ordinal per extraction where present. Map a legacy row by ordinal only while its snapshot fingerprint agrees. A future edit path must round-trip SubjectID when rows are reordered or replaced. Clear the current ordinal for removed observations and retain old links for reconciliation. |
| SQLite `ExtractionFlyerPages` | `ExtractionRunID INTEGER PK/FK`, `PageID UUID FK`. Page identity is independent of extraction revision. Scope legacy page keys to the Reviewer source and its retailer/flyer/page tuple, preserving original case and ambiguity. |
| Azure product and offer bindings | `ProductImages.ProductKey int FK → dbo.Products.ID`. Add `OfferFlyerPages(OfferID bigint PK/FK → dbo.Offers.ID, PageID UUID FK → FlyerPages.PageID)` with a reverse page index. SQLite uses extraction context and an optional offer mapping until the Azure offer is confirmed. |
| SQLite `ImageSyncQueue` | `OperationID UUID PK`, `DeviceID UUID`, `Sequence INTEGER`, `ImageID FK`, `OperationCode code(32)`, `Payload TEXT`, `PayloadHash SHA-256`, `ExpectedRevision INTEGER?`, `DependsOnOperationID UUID? FK → ImageSyncQueue`, `State code(20)`, `Attempts INTEGER`, `CreatedUtc`, `NextAttemptUtc?`, `LeaseExpiresUtc?`, `RemoteRevision INTEGER?`, `ErrorCode code(64)?`. Unique device/sequence and readiness index on state/next-attempt/sequence. Payload is a versioned immutable transport envelope for one operation. Library relationships remain in FK tables. |
| Azure `ImageSyncReceipts` | `OperationID UUID PK`, `ActorUserId UUID FK → Users`, `DeviceID UUID`, `PayloadHash SHA-256`, `Outcome code(20)`, `ResultRevision?`, `ResultBody nvarchar(max)?`, `CompletedUtc`. Store the result with its SQL mutation. An exact authorized replay returns the recorded outcome. Reject an altered payload or actor/device mismatch. |
| Azure `ImagePublicationApprovals` | Future public delivery requires a separate `ApprovalID UUID PK`, `ProductImageID FK`, `ApprovedSha256`, `ApprovedByteLength`, `ApproverUserId UUID FK → Users`, `ApprovedUtc`, `RevokedUtc?`, and `ApprovalEvidenceKey key(256)`. Unique active approval per association. Preserve the existing manifest until explicitly reviewed. Customer artwork remains owner-only in this foundation. |

Public catalogue paths can keep their existing delivery contract during compatibility. New public library reads must verify active approval for the exact association, current bytes and allowed custody, plus catalogue publication rules. A revoked approval or retired association fails closed. Ownership and approval changes require distinct privileged actions and an audit record.

### Relationships

```mermaid
erDiagram
    PRODUCTS ||--o{ PRODUCT_IMAGES : has
    IMAGES ||--o{ PRODUCT_IMAGES : assigned_to
    IMAGES ||--o{ IMAGE_LOCATIONS : stored_at
    IMAGES ||--|| ARTWORK_OWNERSHIP : governed_by
    CUSTOMERS o|--o{ ARTWORK_OWNERSHIP : owns
    USERS o|--o{ ARTWORK_OWNERSHIP : administers
    IMAGES ||--o{ IMAGE_CLASSIFICATIONS : classified_as
    CLASSIFICATIONS ||--o{ IMAGE_CLASSIFICATIONS : defines
    FLYER_PAGES ||--o{ FLYER_PAGE_IMAGES : uses
    IMAGES ||--o{ FLYER_PAGE_IMAGES : assigned_to
    FLYER_PAGES ||--o{ EXTRACTION_FLYER_PAGES : observed_in
    EXTRACTION_RUNS ||--o| EXTRACTION_FLYER_PAGES : cites
    EXTRACTION_RUNS ||--o{ EXTRACTION_IMAGE_SUBJECTS : contains
    PRODUCTS ||--o{ EXTRACTION_IMAGE_SUBJECTS : observed_as
    PRODUCTS ||--o{ OFFERS : offered_as
    OFFERS ||--o| OFFER_FLYER_PAGES : cites
    FLYER_PAGES ||--o{ OFFER_FLYER_PAGES : referenced_by
    IMAGES ||--o{ IMAGE_MATCH_CANDIDATES : left_endpoint
    IMAGES ||--o{ IMAGE_MATCH_CANDIDATES : right_endpoint
    IMAGES ||--o{ IMAGE_SYNC_QUEUE : syncs
    PRODUCT_IMAGES ||--o{ IMAGE_PUBLICATION_APPROVALS : approved_for
```

`PRODUCTS` denotes local product subjects on SQLite and existing catalogue products on Azure. Extraction tables and the outbox are local. Offer bindings, publication approvals and receipts are server-side.

## 3. Migration and backfill sequence

1. **Review the baseline.** Verify target database identity and read live Azure metadata for catalogue keys, publication, account FKs, and any existing image/page objects. Inventory path formats and whether offer page paths are populated. Select a stable Reviewer source namespace, register an additive migration version and record baseline row counts, JSON checksums, extraction states and file reference counts.
2. **Add SQLite tables, then run a repeatable local backfill in a later implementation.** Enable foreign keys for new connections and apply DDL transactionally. Import saved row observations and page identity first. Register archive images by namespaced ArtworkId where sidecar and file agree. Use a stable recorded import key for path-only references. Retain the original path and import state, and hash/decode accessible bytes to capture dimensions. Keep missing or ambiguous references reportable with their extraction provenance. Treat path equality as locator evidence and hash equality as a candidate within the same authorized scope. Re-runs must reuse the source key. Preserve all old JSON, SQLite states, image files and archive sidecars.
3. **Stage offline writes.** Persist image bytes through a temporary file and atomic rename before publishing the database reference. Commit the image metadata, ownership, links and any local outbox entries in one SQLite transaction. Reconcile an orphan file after a crash without deleting legacy artwork. Creation and association can happen offline when bytes are available locally. Provider-backed generation still needs provider connectivity. Record unpublished assignments independent of Commit. Leave outbox delivery inactive until a separate sync integration stage.
4. **Preserve Save and Commit.** Keep current validation, confirmation, draft handling, one canonical path for legacy new-product Commit, reuse behavior and recovery states. Initially backfill only side-table projections. When Save later gains image editing, update its JSON and image projections in the same SQLite transaction. Gate product-association delivery on confirmed Azure mapping. For the future integration, capture definitive ProductID/OfferID results from a committed batch or verified reconciliation, then persist mappings locally. A queue retry must never replay the legacy SQL batch or infer success from a blob alone.
5. **Add Azure tables after baseline review.** Reuse product, offer, customer and user keys, and retain existing catalogue paths as compatibility fields. Treat `SourceDescription` and `FlyerPageNumber` as evidence for page identity. Populate offer page links only for unambiguous retailer/edition/page groups. For trusted `ImageBlobPath` and `FlyerImageBlobPath` values, resolve through known storage roots, preserve case, reject untrusted hosts or unusable paths, and remove credentials from any recorded locator. Backfill verified assets and associations with deterministic import keys. Preserve unresolved references for review. Repeated product paths can share an ImageID only after scope and bytes are verified. Existing product paths can seed primary links without generating new approvals. Avoid importing CI/KI history or assigning ownership from a public product association. Verify counts, sampled byte hashes, account isolation and repeatability before any read cutover.
6. **Adopt sync through a separately reviewed API.** Use authenticated, role-scoped upload initiation/finalization and a batched operation endpoint with per-operation results. The server chooses private object keys and verifies JPEG type, dimensions, length and hash before attaching content. Use create-only keys for new bytes. Upload and SQL can fail separately, so finalize only after storage verification and reconcile staged objects by operation ID. Return confirmed IDs and revisions. Require an expected revision for mutable associations and report a conflict with an authorized current revision. Retry transport failures with the same operation ID, backoff and lease expiry. For conflicts, keep the local intent and require a new operation after review. Start with push plus authorized reconciliation reads. A later pull feed needs a server cursor, per-scope tombstones and revocation handling.

Queue states are `WaitingForMapping, Pending, InFlight, Retry, Conflict, Applied, Blocked`. Recheck actor and ownership on every query and replay. A catalogue reviewer role does not confer private gallery access. Match search, hashing lookups, model inputs, telemetry, cached bytes and conflict responses must respect the same scope so they cannot reveal another customer's content or its existence. Keep CI attempt accounting and private history in CI. KI needs its own authority and access rules before its adapter is designed.

## 4. Risks and decisions

| Risk or decision | Proposed treatment |
|---|---|
| Azure schema drift and migration numbering | Verify live metadata first. Existing Azure migration 014 covers catalogue publication, so assign the Image Library an unused database migration identifier when implementing it. |
| Mutable legacy basenames and missing metadata | Fingerprint bytes and preserve locator history. Surface collisions and missing files. Do not infer origin, owner or approvals from filenames. |
| Draft rows lack identity and legacy page names can repeat | Add persistent subject keys before editable round-tripping. Confirm page identity rules for repeated filenames, moved roots and reissued flyers before cross-device reuse. |
| Operator archives lack a stable author in some records | Use unresolved or catalogue custody based on evidence. Preserve original attribution and leave administrator ownership unset until it can be substantiated. |
| Concurrent edits and current Commit recovery | Use revision checks, dependency ordering and recorded outcomes for sync. Keep uncertain legacy Commit outcomes in the existing reconciliation flow. |
| Legacy serving and approval transition | Decide who authorizes migration of the existing curated allowlist and how revocation propagates before any new delivery route. Publishing a product does not publish CI or KI artwork. |
| Private storage and data retention | Confirm scope boundaries, local caching policy, tombstone and receipt retention, and who can resolve disputes before enabling sync. |
| Product Merge | Keep disabled. Match candidates suggest image reuse without merging a product, deleting an image or repointing existing associations. |

## 5. Recommended first implementation step

Once implementation is separately authorized, build the additive SQLite migration and deterministic read-only backfill preview against a disposable copy of the Reviewer database. Compare the existing rows, JSON, states and file references before and after a subsequent migration rehearsal. Exercise missing files, multiple images per product, shared images, offline assignment, and unapplied or ambiguous Commit outcomes before wiring any UI or remote delivery.

**Design backlog — rename the Windows Reviewer's existing “Crater It!” action to “Classic Crater”.** Scope the item to the Reviewer's catalogue-artwork labels and help text. Customer Crater It retains its existing name.
