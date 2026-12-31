package uk.robdh.localmusic

/** One collection card; the library is a distinct view, not a synthetic playlist. */
internal data class HomeCollection(
    val title: String,
    val tracks: List<Track>,
    val artwork: PlaylistArt?,
    val isLibrary: Boolean = false
)

internal data class DetailQueue(val tracks:List<Track>,val title:String,val position:Int)

internal object PhoneHome {
    fun detailTracks(snap:Snapshot,currentList:String,libraryMode:Boolean):List<Track> =
        if(libraryMode)snap.tracks else snap.lists.firstOrNull{it.name==currentList}?.tracks.orEmpty()

    fun selectedTrackQueue(visibleTracks:List<Track>,position:Int,source:String,query:String,filtered:Boolean):DetailQueue? =
        if(position in visibleTracks.indices)DetailQueue(visibleTracks,CarBrowse.queueSourceTitle(source,query,filtered),position)else null

    fun collectionQueue(snap:Snapshot,currentList:String,libraryMode:Boolean):DetailQueue? {
        val tracks=detailTracks(snap,currentList,libraryMode)
        return if(tracks.isNotEmpty())DetailQueue(tracks,if(libraryMode)"Library" else currentList,0)else null
    }

    fun collections(snapshot: Snapshot): List<HomeCollection> =
        LibraryCore.playlistNames(snapshot.lists).mapNotNull { name ->
            snapshot.lists.firstOrNull { it.name.equals(name, true) }
                ?.let { HomeCollection(it.name, it.tracks, it.artwork) }
        } + HomeCollection("Library", snapshot.tracks, null, true)
}
