package uk.robdh.localmusic

/** One collection card; the library is a distinct view, not a synthetic playlist. */
internal data class HomeCollection(
    val title: String,
    val tracks: List<Track>,
    val artwork: PlaylistArt?,
    val isLibrary: Boolean = false
)

internal object PhoneHome {
    fun collections(snapshot: Snapshot): List<HomeCollection> =
        LibraryCore.playlistNames(snapshot.lists).mapNotNull { name ->
            snapshot.lists.firstOrNull { it.name.equals(name, true) }
                ?.let { HomeCollection(it.name, it.tracks, it.artwork) }
        } + HomeCollection("Library", snapshot.tracks, null, true)
}
