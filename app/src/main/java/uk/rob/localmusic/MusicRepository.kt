package uk.rob.localmusic

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.DocumentsContract
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import org.json.JSONObject
import org.json.JSONArray
import java.io.File
import java.util.concurrent.Executors

data class Snapshot(val tracks: List<Track>, val lists: List<MusicList>, val errors: List<String>) {
    val artworkIndex:Map<String,Track> by lazy { tracks.associateBy { Artwork.id(it.uri) } }
}

object MusicRepository {
    private val executor = Executors.newSingleThreadExecutor()
    @Volatile var snapshot: Snapshot? = null
        private set
    fun root(ctx: Context): Uri? = ctx.getSharedPreferences("library",0).getString("root",null)?.let(Uri::parse)
    fun setRoot(ctx: Context, uri: Uri) {
        ctx.getSharedPreferences("library",0).edit().putString("root",uri.toString()).apply()
        snapshot = null
    }
    fun scan(ctx: Context, force: Boolean = false, done: (Result<Snapshot>) -> Unit) {
        val app = ctx.applicationContext
        executor.execute {
            done(runCatching {
                if (!force) snapshot?.let { return@runCatching it }
                val tree = root(app) ?: error("Choose your Music folder first")
                scanSync(app,tree).also { snapshot = it }
            })
        }
    }
    private data class FileEntry(val path:String,val uri:Uri,val size:Long,val modified:Long)
    private fun scanSync(ctx: Context, tree: Uri): Snapshot {
        val resolver = ctx.contentResolver
        val files = mutableListOf<FileEntry>()
        val errors = mutableListOf<String>()
        val columns = arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED)
        fun walk(id: String, prefix:String) {
            val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree,id)
            resolver.query(children,columns,null,null,null)?.use { cursor ->
                while(cursor.moveToNext()) {
                    val docId=cursor.getString(0); val name=cursor.getString(1); val mime=cursor.getString(2)
                    val path = if(prefix.isEmpty()) name else "$prefix/$name"
                    if(name.startsWith(".")) continue
                    if(mime == DocumentsContract.Document.MIME_TYPE_DIR) walk(docId,path)
                    else files.add(FileEntry(path,DocumentsContract.buildDocumentUriUsingTree(tree,docId),cursor.getLong(3),cursor.getLong(4)))
                }
            } ?: error("Cannot read $prefix")
        }
        walk(DocumentsContract.getTreeDocumentId(tree),"")
        val cacheFile = File(ctx.cacheDir,"metadata.json")
        val old = runCatching { JSONObject(cacheFile.readText()) }.getOrDefault(JSONObject())
        val fresh = JSONObject()
        val music = files.filter { it.path.substringAfterLast('.').lowercase() in setOf("flac","mp3","m4a","aac","wav","ogg","opus","alac") }
        val tracks = music.map { file ->
            val key = file.uri.toString()
            val stamp = "${file.size}:${file.modified}"
            var track: Track? = null
            val cached = old.optJSONObject(key)
            if(file.modified>0 && cached?.optString("stamp") == stamp) {
                runCatching {
                    val obj=cached.getJSONObject("tags")
                    val tags=obj.keys().asSequence().associateWith { k -> obj.getJSONArray(k).let { a -> List(a.length()) { a.getString(it) } } }
                    track=Track(file.path,key,tags,cached.optLong("duration"))
                }
            }
            if (track == null) {
                track = try {
                    if(file.path.endsWith(".flac",true)) {
                        val (tags,duration) = resolver.openInputStream(file.uri)!!.buffered().use { LibraryCore.readFlac(it) }
                        Track(file.path,key,tags,duration)
                    } else {
                        val retriever=MediaMetadataRetriever()
                        try {
                            retriever.setDataSource(ctx,file.uri)
                            val tags = mapOf("TITLE" to MediaMetadataRetriever.METADATA_KEY_TITLE,"ARTIST" to MediaMetadataRetriever.METADATA_KEY_ARTIST,
                                "ALBUM" to MediaMetadataRetriever.METADATA_KEY_ALBUM,"GENRE" to MediaMetadataRetriever.METADATA_KEY_GENRE)
                                .mapNotNull { (k,v) -> retriever.extractMetadata(v)?.let { k to listOf(it) } }.toMap()
                            Track(file.path,key,tags,retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull()?:0)
                        } finally { retriever.release() }
                    }
                } catch(e:Exception) {
                    errors.add("${file.path}: metadata unavailable")
                    Track(file.path,key,emptyMap())
                }
            }
            val result = track!!
            val jsonTags = JSONObject()
            result.tags.forEach { (k,v) -> jsonTags.put(k, JSONArray(v)) }
            fresh.put(key,JSONObject().put("stamp",stamp).put("tags",jsonTags).put("duration",result.durationMs))
            result
        }.sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER){it.title})
        runCatching { cacheFile.writeText(fresh.toString()) }
        val filePlaylists = files.filter { it.path.endsWith(".m3u",true)||it.path.endsWith(".m3u8",true) }.mapNotNull { f ->
            try {
                val content=resolver.openInputStream(f.uri)!!.bufferedReader(Charsets.UTF_8).use { it.readText() }
                LibraryCore.playlist(f.path.substringAfterLast('/').substringBeforeLast('.'),f.path,content,tracks)
            } catch(e:Exception) { errors.add("${f.path}: unreadable playlist"); null }
        }.sortedBy { it.name.lowercase() }
        val generated = LibraryCore.generated(tracks).filter { g -> filePlaylists.none { it.name.equals(g.name,true) } }
        return Snapshot(tracks,filePlaylists+generated,errors)
    }

    fun item(track:Track): MediaItem = MediaItem.Builder().setMediaId(track.uri).setUri(track.uri)
        .setMediaMetadata(MediaMetadata.Builder().setTitle(track.title).setArtist(track.artist).setAlbumTitle(track.album).setArtworkUri(Artwork.uri(track)).setIsPlayable(true).setIsBrowsable(false).setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC).build()).build()
}
