package uk.robdh.localmusic

import java.security.MessageDigest
import java.util.Base64

/** Android adapters for shared order-preserving browsing and search policies. */
object CarBrowse {
    const val QUEUE_SOURCE_KEY = "uk.robdh.localmusic.QUEUE_SOURCE"
    const val QUEUE_SHUFFLE_KEY = "uk.robdh.localmusic.QUEUE_SHUFFLE"

    fun inferQueueTitle(library:List<Track>,lists:List<MusicList>,ids:List<String>):String? =
        NativeCore.call("infer_title","library" to library.map(Track::uri),
            "lists" to lists.map{mapOf("name" to it.name,"ids" to it.tracks.map(Track::uri))},"ids" to ids)

    fun orderedLists(lists:List<MusicList>):List<MusicList> =
        NativeCore.call<List<Int>>("order_lists","names" to lists.map(MusicList::name)).map(lists::get)

    fun directCount(size:Int):Int=NativeCore.call("direct_count","size" to size)

    fun sections(size:Int):List<IntRange> =
        NativeCore.call<List<List<Int>>>("sections","size" to size).map{it[0]..it[1]}

    fun section(size:Int,start:Int):IntRange?=sections(size).firstOrNull{it.first==start}

    internal fun calBrowse(size:Int,limit:Int,pageSize:Int):CoreCalBrowse =
        NativeCore.call("cal_browse","size" to size,"limit" to limit,"pageSize" to pageSize)

    fun matches(track:Track,query:String):Boolean=NativeCore.call("car_matches","track" to track,"query" to query)

    fun search(tracks:List<Track>,query:String):List<IndexedValue<Track>> =
        NativeCore.searchIndices(tracks,"car",query).map{IndexedValue(it,tracks[it])}

    /** Search result IDs survive both native browser paging and Media3 legacy transports.
     * The full ordered match fingerprint rejects stale results instead of silently shifting
     * the selected occurrence, even when a playlist/library changes between display and play.
     */
    internal class SearchScope(val query:String, val tracks:List<Track>) {
        private val signature=MessageDigest.getInstance("SHA-256").apply {
            tracks.forEach { track ->
                val bytes=track.uri.toByteArray(Charsets.UTF_8)
                update(bytes.size.toString().toByteArray(Charsets.US_ASCII))
                update(':'.code.toByte())
                update(bytes)
            }
        }.digest().joinToString(""){"%02x".format(it)}
        private val encodedQuery=Base64.getUrlEncoder().withoutPadding()
            .encodeToString(query.toByteArray(Charsets.UTF_8))
        val title:String get()=queueSourceTitle("Library",query)
        fun idAt(position:Int):String {
            require(position in tracks.indices)
            return "search/$encodedQuery/$position/$signature"
        }
    }

    internal data class SearchSelection(val tracks:List<Track>,val position:Int,val title:String)

    internal fun searchScope(tracks:List<Track>,query:String):SearchScope =
        SearchScope(query.trim(),search(tracks,query.trim()).map(IndexedValue<Track>::value))

    internal fun isSearchId(mediaId:String)=mediaId.startsWith("search/")

    internal fun resolveSearchId(tracks:List<Track>,mediaId:String):SearchSelection? {
        val parts=mediaId.split('/')
        if(parts.size!=4 || parts[0]!="search")return null
        val position=parts[2].toIntOrNull()?:return null
        val query=runCatching {
            String(Base64.getUrlDecoder().decode(parts[1]),Charsets.UTF_8)
        }.getOrNull()?.takeIf{it.isNotBlank()}?:return null
        val scope=searchScope(tracks,query)
        if(position !in scope.tracks.indices || scope.idAt(position)!=mediaId)return null
        return SearchSelection(scope.tracks,position,scope.title)
    }

    internal fun queueSourceTitle(source:String,query:String="",filtered:Boolean=false):String =
        when {
            query.isNotBlank()->"$source · Search: ${query.trim()}"
            filtered->"$source (filtered)"
            else->source
        }

    fun matchingLists(lists:List<MusicList>,query:String):List<MusicList> =
        NativeCore.call<List<Int>>("matching_lists","names" to lists.map(MusicList::name),"query" to query).map(lists::get)

    fun voiceSelection(tracks:List<Track>,orderedLists:List<MusicList>,query:String):Pair<List<Track>,String> {
        val indices=tracks.mapIndexed{index,track->track.uri to index}.toMap()
        val lists=orderedLists.map{CorePlaylist(it.name,it.tracks.mapNotNull{t->indices[t.uri]},it.missing,it.artwork)}
        val chosen=NativeCore.call<CorePlaylist>("voice_select","tracks" to tracks,"lists" to lists,"query" to query)
        return chosen.members.map(tracks::get) to chosen.name
    }
}
