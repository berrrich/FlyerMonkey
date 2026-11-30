# Mission 017 — Reviewer Duplicate Decision Gate

The Windows Reviewer shows a decision badge above its existing catalogue and offer controls. Orange means a likely duplicate or deferred decision needs attention. Green confirms a current product decision. Gray indicates a successful check with no likely match. The warning badge identifies a stale or unavailable lookup. The Reviewer artwork action now reads **Classic Crater**.

## Save, Commit and artwork

- The gate uses the existing `ProductIdentity` and `OfferIdentity` rules. Product decisions keep their existing identity snapshot. Offer decisions now also save a fingerprint of the proposed offer and its product, retailer, dates, and terms in the existing extraction JSON. Previous offer confirmations without a fingerprint require reconfirmation for an existing product. Edits clear transient matches, and operators can refresh them from the card.
- **Review later** remains saveable locally for products and offers. Commit refuses deferred or unresolved likely matches. Under the existing SQL transaction locks it revalidates the complete batch before claiming the SQLite draft, inserting rows, or uploading images. This catches matches that appeared after the initial lookup, including likely duplicates between cards in the same batch. A claim also checks that the saved JSON still matches the reviewed snapshot. A valid explicit OfferID reuse calls neither insert. Product reuse only inserts the confirmed new offer, if needed, and does not upload or replace the canonical image.
- **Classic Crater** requires a current catalogue lookup and an explicit current product decision. A likely unresolved match prompts for a decision. A confirmed existing ProductID offers to open its current canonical artwork through the existing public image route. This requires that the image is publicly accessible and leaves any local reference and archive untouched. A confirmed new product can use the existing generation workflow. The correction editor entry point shares the gate.

## Automatic generation investigation

Get Data restores a draft or extracts the page, then starts catalogue and offer checks asynchronously. It has no artwork generation call. The existing provider queue can handle two concurrent card requests, but Get Data itself is too early to infer eligibility or spending intent.

The proposed opt-in starts after review, with a page-level **Generate for selected new products** action. Show the exact cards, request count and cost estimate before confirmation. Default to cards with a current successful lookup, explicit new-product decisions and no working artwork. Skip existing products, stale or unavailable lookups and pending duplicates. Use the existing queue and archive, expose per-card cancellation, and require an explicit retry for any uncertain provider result. This workflow remains a proposal.

## Verification and limits

- **202 Reviewer Editing checks passed** using temporary SQLite, fake catalogue and offer reads, and in-memory write delegates. They exercise persisted decisions across Save and reload, neutral and warning states, stale and deferred choices, explicit ProductID and OfferID reuse, and new product creation.
- Regression runs covered 76 Reviewer Workflow, 60 Image Management, 123 Classic, 14 Reviewer Safety and 39 Image Library checks.
- Live Azure Commit and the public image preview were outside these tests. An unpublished product or missing canonical image may be unavailable through the public preview. A second likely duplicate of a newly entered card requires correction of the cards or an explicit separate-product decision before committing the batch.

No Azure writes, schema migrations on live data, deployment, Git operations or paid generation occurred. Product Merge stayed disabled.
