# Mission 017A — Reviewer polish and image investigation

## The Wafer Club

The saved SQLite draft is extraction run 36, card ordinal 7 (zero-based), with SubjectID `85617c83-56e2-45a1-a143-98fe1e3b2bd3`. It records product and brand “The Wafer Club”, a 350 g pack, the Snacks category, and a blank variant. Its current `ArtworkId` and `ImageFilePath` point to the later wafer-tin JPEG, artwork `c3f2955507874f088f5ae02742262cd2`. That file displays the tin and wafer rolls.

The earlier JPEG, `8174e4c4a3e14d0e8095a5ff38b6b06f`, visibly contains green beans. It is the exact image recorded in its own Wafer Club generation sidecar, verified by SHA-256. The starting prompt used a repeated brand/name and weight with no description of the tin or wafers. The event log records that the prior one-click workflow assigned that output and subsequently retained it as superseded when the later proposal was accepted. Another intermediate proposal, `c720632bd033493297659135c73273f2`, has a generation event and no assignment event in the inspected archive.

The evidence establishes unrelated generated output and automatic assignment in the old workflow. It gives no evidence that the affected card loaded another product's image, or that fallback or stale card state showed the beans. The old archived metadata lacks SubjectID, so its lineage is supported by the matched hash, sidecar and assignment history. The current saved row is already corrected. No data repair was applied.

The inspected database had 167 rows. All 146 non-empty image paths existed. The other 21 rows were committed with neither an image path nor an ArtworkId. Two names also appear in archive sidecars, which is insufficient to assign the artwork. The cause of those unassigned rows remains unverified. Repair would require independent per-product evidence.

## Changes

- **Catalogue matches and decision** opens by default. **Similar offers** stays collapsed. Existing matching rules and saved decisions carry through.
- Promotion selection supports **Rewards / Bonus Points** alongside multiple existing types and preserves previously saved labels outside the current list. Read-only Azure inspection found nine existing `dbo.PromotionTypes` lookup rows, the `dbo.OfferPromotionTypes` relation, and the `dbo.Offers.PromotionTypes` `nvarchar(max)` column. The Windows Reviewer already serializes promotion selections to that column as a JSON array and writes no lookup links. This change follows that path.
- The Pages pane moves one logical item per standard mouse-wheel notch. Scrollbar behavior and the default path for fine deltas or stylus input are preserved. Hardware that presents touchpad scrolls as standard wheel notches could follow the same one-item behavior.
- Cards and the image editor show the shared Comet Trolley with an unavailable label when an assigned image cannot be loaded. **Retry image** reopens the original path. The placeholder never changes the working reference.
- Before Classic Crater can call the provider, a local check looks for enough identity and appearance information. It recognizes named fresh produce and checks packaged products for descriptive details. Ambiguous cards open the requested description dialog. Cancelling preserves the working image. The check is conservative and operators can supply details for products it does not recognize.
- Both generation paths create archived proposals. Only explicit acceptance changes the working image. Acceptance checks the captured subject, product description, current path and ArtworkId, and verifies the proposal bytes against the archive hash. Rejection retains the proposal history and prompts for a better description before another manually initiated attempt. Save persists accepted working references, while unaccepted proposals stay in the archive.

## Verification

**520 checks passed** across Reviewer Workflow (95), Reviewer Editing (203), Image Management (60), Reviewer Classic (123), and Image Library (39). The WPF checks exercised missing and corrupt images, retry, the description dialog and cancellation, standard and fine wheel deltas, and multi-select promotions. Fake-provider and disposable SQLite fixtures verified proposal rejection, explicit acceptance, draft reload, and artwork preservation. The live database preview verified all 146 referenced images and reported zero archive issues.

No Azure writes, live Reviewer migrations, paid generation, deployment or Git operations occurred. Product Merge stayed disabled.
