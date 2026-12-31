package uk.robdh.localmusic

import java.io.InputStream
import java.util.Locale

typealias Tags = Map<String,List<String>>

/** Android-facing track metadata. Display accessors do not select or reorder songs. */
data class Track(val path: String, val uri: String, val tags: Tags, val durationMs: Long = 0) {
    fun tag(key: String) = tags[key.uppercase(Locale.ROOT)]?.firstOrNull().orEmpty()
    val title get() = tag("TITLE").ifBlank { path.substringAfterLast('/').substringBeforeLast('.') }
    val artist get() = tag("ARTIST").ifBlank { "Unknown artist" }
    val album get() = tag("ALBUM").ifBlank { "Unknown album" }
    val rating get() = tag("RATING").toIntOrNull()
    val christmas get() = tags["SEASON"].orEmpty().any { it.equals("Christmas", true) }
}
data class MusicList(val name: String, val tracks: List<Track>, val missing: List<String> = emptyList(), val artwork: PlaylistArt? = null, val monoArtwork: PlaylistArt? = null)

/** Thin platform adapter: shared core/ owns parsing, matching and ordering policies. */
object LibraryCore {
    fun readFlac(stream:InputStream):Pair<Tags,Long> = NativeCore.readFlac(stream)
    fun readOpus(stream:InputStream):Pair<Tags,Long> = NativeCore.readOpus(stream)

    fun playlist(name:String,location:String,content:String,tracks:List<Track>):MusicList =
        NativeCore.call<CorePlaylist>("playlist_paths","name" to name,"location" to location,
            "content" to content,"paths" to tracks.map(Track::path)).toMusicList(tracks)

    fun playlistNames(lists:List<MusicList>):List<String> =
        NativeCore.call("playlist_names","names" to lists.map(MusicList::name))

    fun fastScrollIndex(size:Int,fraction:Float):Int =
        NativeCore.call("fast_scroll_index","size" to size,"fraction" to fraction)

    fun scrollPosition(index:Int,size:Int):String =
        NativeCore.call("scroll_position","index" to index,"size" to size)

    fun generated(tracks:List<Track>,existingNames:List<String> = emptyList()):List<MusicList> =
        NativeCore.call<List<CorePlaylist>>("generated","tracks" to tracks,"existingNames" to existingNames)
            .map{it.toMusicList(tracks)}

    fun orderedTracks(tracks:List<Track>):List<Track> =
        NativeCore.call<List<Int>>("order_tracks","tracks" to tracks).map(tracks::get)
}
