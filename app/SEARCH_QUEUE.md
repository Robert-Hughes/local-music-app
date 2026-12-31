# Android queue selection

The handset's track row, the native Android Auto media browser and the
templated Android Auto UI all queue the complete **displayed search result**
when a user selects an individual result. The order is the existing search
order; selecting the same recording at two different positions selects the
corresponding occurrence. Outside search, a track selection uses the normal
collection queue. Handset rating and Christmas filters also restrict the
individual track queue.

Play and Shuffle on a collection always use the entire playlist or Library,
even while the handset displays a filtered view. Explicit playlist actions in
the legacy Auto search interface still play the chosen complete playlist.
Ordinary voice queries continue to use the separate voice-selection policy.

Car search rows send an opaque search ID over Media3 containing the encoded
query, the result position, and a SHA-256 fingerprint of the ordered match
identities. Both car presentation paths generate the same IDs. The service
re-resolves the complete query (not the page supplied to the car host), checks
the fingerprint and validates the precise result position before creating the
queue. If a changed library makes an ID stale, it rejects the selection rather
than widening the queue to the entire Library. Explicit Add to queue retains
its single-track behavior.

Search queue labels follow the existing collection name, then
` · Search: <query>`, e.g. `Library · Search: astra`. A handset filter
without a text query says `Main (filtered)`. As with existing playlist
selection, if shuffle was already enabled, the chosen occurrence plays first
and the remaining items follow the shuffle traversal.

Regression coverage: handset row and whole-collection action policy,
ordered duplicate occurrences, paged car matches, stale IDs and encoded
queries. A device/Android Auto host integration smoke test is still needed
after the next install; the unit tests use synthetic tracks.
