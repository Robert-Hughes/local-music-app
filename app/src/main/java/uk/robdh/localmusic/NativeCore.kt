package uk.robdh.localmusic

import com.google.gson.GsonBuilder
import com.google.gson.JsonElement
import com.google.gson.reflect.TypeToken
import java.io.InputStream

/** JNI of the same v1 JSON ABI used by native Windows hosts. Kotlin models are
 * platform-facing DTOs; pure policies live in core/ and have no Kotlin fallback.
 */
internal object NativeCore {
    private val gson=GsonBuilder().serializeNulls().disableHtmlEscaping().create()
    init {
        System.loadLibrary("local_music_core")
        check(nativeAbiVersion()==1) { "Incompatible local music core" }
    }
    private external fun nativeAbiVersion():Int
    private external fun nativeCall(operation:String,request:String):String
    private external fun nativeReadFlac(input:InputStream):String
    private external fun nativeReadOpus(input:InputStream):String
    private external fun nativeReadId3(input:InputStream):String
    private external fun nativeEncodeSnapshot(root:String,snapshot:String):ByteArray
    private external fun nativeDecodeSnapshot(root:String,data:ByteArray):String

    internal inline fun <reified T> call(operation:String,vararg values:Pair<String,Any?>):T =
        decode(invoke(operation,values.toMap()))
    internal fun invoke(operation:String,request:Any?):String=nativeCall(operation,gson.toJson(request))
    internal inline fun <reified T> decode(json:String):T=parse(json,object:TypeToken<T>(){}.type)
    internal fun <T> parse(json:String,type:java.lang.reflect.Type):T=gson.fromJson(json,type)

    private data class Flac(val tags:Tags,val durationMs:Long)
    fun readFlac(input:InputStream):Pair<Tags,Long> =
        decode<Flac>(nativeReadFlac(input)).let{it.tags to it.durationMs}

    fun readOpus(input:InputStream):Pair<Tags,Long> =
        decode<Flac>(nativeReadOpus(input)).let{it.tags to it.durationMs}

    fun readId3(input:InputStream):Tags = decode<Flac>(nativeReadId3(input)).tags

    fun encodeSnapshot(root:String,snapshot:CoreSnapshot):ByteArray=
        nativeEncodeSnapshot(root,gson.toJson(snapshot))
    fun decodeSnapshot(root:String,data:ByteArray):CoreSnapshot=
        decode(nativeDecodeSnapshot(root,data))

    private data class SearchEntry(val source:List<Track>,val handle:Long)
    private val searchCache=mutableListOf<SearchEntry>()

    /** A few immutable collection identities share pre-normalized Rust indexes.
     * Keystrokes transfer only the query/options and result indexes, not a library.
     * The lock prevents evicting a handle during another caller's lookup. */
    fun searchIndices(tracks:List<Track>,mode:String,query:String,rating:Boolean=false,christmas:Boolean=false):List<Int> =
        synchronized(searchCache) {
            val index=searchCache.indexOfFirst{it.source===tracks}
            val entry=if(index>=0)searchCache.removeAt(index) else {
                if(searchCache.size>=4)call<Boolean>("search_index_release","handle" to searchCache.removeAt(0).handle)
                SearchEntry(tracks,call("search_index_create","tracks" to tracks))
            }
            searchCache.add(entry)
            call("search_index_query","handle" to entry.handle,"mode" to mode,"query" to query,
                "rating" to rating,"christmas" to christmas)
        }

    fun clearSearchIndexes()=synchronized(searchCache) {
        searchCache.forEach{call<Boolean>("search_index_release","handle" to it.handle)}
        searchCache.clear()
    }

    fun phoneFilter(tracks:List<Track>,query:String,rating:Boolean,christmas:Boolean):List<Track> =
        searchIndices(tracks,"phone",query,rating,christmas).map(tracks::get)

    fun portableQueue(ids:List<String>,tracks:List<Track>):List<String>? =
        call("portable_queue","ids" to ids,"tracks" to tracks.map{mapOf("path" to it.path,"uri" to it.uri)})
}

internal data class CorePlaylist(
    val name:String,
    val members:List<Int>,
    val missing:List<String>,
    val artwork:PlaylistArt?,
    val monoArtwork:PlaylistArt? = null
) {
    fun toMusicList(tracks:List<Track>):MusicList=MusicList(name,members.map(tracks::get),missing,artwork,monoArtwork)
}
internal data class CoreSnapshot(val tracks:List<Track>,val lists:List<CorePlaylist>,val errors:List<String>)
internal data class CoreCalBrowse(val direct:Int,val groups:List<List<Int>>)
internal data class CoreGateResult(
    val state:JsonElement,val token:Long,val result:Boolean?,val issuedToken:Long?,
    val canCheckpoint:Boolean,val selectionPending:Boolean,val explicitPending:Boolean
)
internal data class CoreSkipResult(val state:JsonElement?,val positionMs:Long?)
