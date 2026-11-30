# Mission 016 — Durable extraction IDs and image versions

## Extraction identity

Fresh provider output and manually created cards receive a local `SubjectID` GUID. The Reviewer edits cards in place, serializes the GUID with each card on Save, and reloads it through both saved-page and Commit reads. Commit keeps its existing batch claim and acknowledgement behavior. The subject GUID identifies the extracted card independently of its product, offer, image, or row order.

For a legacy snapshot the two read paths derive the same GUID from the extraction run ID, original ordinal and normalized JSON card. Reads leave SQLite untouched. Save persists the GUID alongside the existing fields. The explicit import rehearsal also persists missing IDs for saved, claimed and committed runs, preserving other JSON fields, timestamps, and status. Unknown JSON fields survive subsequent saves. Duplicate or invalid explicit IDs fail validation. Legacy derivation is local to the Reviewer database. Cross-database identity and account semantics belong to future sync work.

After migration 016, Save refreshes imported subjects' ordinal projection by GUID. A removed row loses its current ordinal while its subject and historical links remain. A newly added card persists its own GUID on Save and gains a library subject when it is imported. The normal Reviewer Save and Commit services continue to work on databases without either Image Library migration.

[Extraction identity](../FlyerMonkey.Reviewer.Windows/Services/ExtractionIdentity.cs) · [SQLite migration](../database/migrations/sqlite/016_001_ExtractionImageVersions.sql)

## Image versioning

The disposable import registers a stable archive GUID. A version is identified by that archive scope, verified source lineage and SHA-256. A Classic Crater record must match its sidecar evidence. A path-only image uses its legacy locator as lineage. Unresolved references and mismatches remain preview findings. Before registering a version the importer rechecks the exact bytes against the preview. Reuse requires the same scoped source and bytes, with consistent catalogue custody. Identical content from a different lineage is not automatically merged.

The local key is `<ImageID>/<sha256>.jpg` under a separate version root. The importer publishes via a temporary file and a create-only rename. An existing key is reused only after byte-for-byte comparison. The legacy local path is retained as an observed locator and the original JSON path stays in place. Only the verified copy is immutable. SQLite prevents in-place changes to the verified identity, digest or byte length. A changed legacy image produces another ImageID and a new entry in `ExtractionSubjectImageVersions`. Existing primary links remain pinned while the new version is available for review. This also avoids silently switching an established link when an old path has drifted.

New Reviewer catalogue uploads target `product-images/versions/sha256/<sha256>.jpg` with `If-None-Match: *`. On a recognized already-existing response, the uploader verifies the stored length and digest before returning the key. The product reader accepts the nested path. Existing Azure database paths and blobs are preserved. The SQLite rehearsal makes no Blob calls. CI files, private routes, rights records and the publication allowlist are outside this writer.

[Disposable import](../tools/ReviewerImageLibrary/ExtractionImageImport.cs) · [Catalogue upload](../FlyerMonkey.Reviewer.Windows/Services/ProductImageUploadService.cs)

## Verification

```powershell
dotnet run --project tests/ReviewerImageLibrary.Checks -p:NuGetAudit=false -- DATA/FlyerMonkey.db
dotnet run --project tests/ReviewerClassic.Checks -p:NuGetAudit=false --no-launch-profile
dotnet run --project tests/CustomerCrater.Checks --no-build
```

- **39 SQLite checks passed.** Both migrations ran on a disposable backup. The suite used synthetic image and sidecar fixtures to verify Save and SQLite-side Commit, legacy ID and field preservation, reorder and edit with an existing shared link, repeat import, changed-byte versioning, old-file integrity, and CI entitlement preservation. The source database hash was unchanged. Existing production artwork was not imported.
- **123 offline Reviewer Classic checks passed.** The fake Blob transport verified the create-only header, digest key, replay, mismatch rejection and clean separation of changed bytes. It made no network requests.
- **14 Reviewer Safety checks passed** on a disposable database without the Image Library migrations, including repeated Save and blocked Commit retries.
- **147 offline Customer Crater checks passed.** The suite covered anonymous denial, account-scoped preview and generation authorization.

## Remaining decisions and limits

- Live migration still requires an explicitly selected Reviewer database and archive, a stable archive GUID, a managed version root, and a before-and-after preview. The importer is exercised by the disposable test runner. The existing preview CLI remains read-only.
- Historical bytes already lost to a legacy overwrite cannot be reconstructed from a path alone. An unresolved or mismatched sidecar needs independent evidence before import. An existing pinned link requires an explicit action to adopt a later version.
- Files and SQLite do not share a transaction. If SQLite rolls back after a file is written, an unreferenced verified file can remain. The deterministic ID lets an exact retry reuse that file after verifying its bytes.
- Live Azure SQL and Blob behavior was outside the run. There were no live database migrations, Azure writes, deployments, Git operations, production image modifications or changes to Product Merge.
