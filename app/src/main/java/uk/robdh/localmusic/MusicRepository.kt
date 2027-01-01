package uk.robdh.localmusic

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.DocumentsContract
import android.os.SystemClock
import android.util.AtomicFile
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import org.json.JSONObject
import org.json.JSONArray
import java.io.File
import java.util.concurrent.Executors

data class Snapshot(val tracks: List<Track>, val lists: List<MusicList>, val errors: List<String>) {
    val artworkIndex:Map<String,Track> by lazy { tracks.associateBy { Artwork.id(it.uri) } }
    val monoArtworkIndex:Map<String,PlaylistArt> by lazy { lists.mapNotNull { it.monoArtwork }.associateBy { Artwork.id(it.cacheKey) } }
    val playlistArtworkIndex:Map<String,PlaylistArt> by lazy { lists.mapNotNull { it.artwork }.associateBy { Artwork.id(it.cacheKey) } }
}

object MusicRepository {
    private val executor = Executors.newSingleThreadExecutor()
    private val readers = Executors.newSingleThreadExecutor()
    private val stateLock = Any()
    @Volatile var snapshot: Snapshot? = null
        private set
    @Volatile private var snapshotRoot: String? = null
    private var lastFreshRoot: String? = null
    private var lastFreshAt = -60_000L
    fun root(ctx: Context): Uri? = ctx.getSharedPreferences("library",0).getString("root",null)?.let(Uri::parse)
    fun setRoot(ctx: Context, uri: Uri) = synchronized(stateLock) {
        ctx.getSharedPreferences("library",0).edit().putString("root",uri.toString()).apply()
        snapshot = null; snapshotRoot = null; lastFreshRoot = null
        NativeCore.clearSearchIndexes()
    }
    private fun current(tree: Uri): Snapshot? = synchronized(stateLock) {
        snapshot.takeIf { snapshotRoot == tree.toString() }
    }
    private fun publish(ctx: Context, tree: Uri, snap: Snapshot, fresh: Boolean): Snapshot = synchronized(stateLock) {
        check(root(ctx) == tree) { "Library folder changed" }
        snapshotRoot = tree.toString(); snapshot = snap
        if(fresh) { lastFreshRoot = tree.toString(); lastFreshAt = SystemClock.elapsedRealtime() }
        snap
    }
    private fun authorized(ctx: Context, tree: Uri): Boolean =
        ctx.contentResolver.persistedUriPermissions.any { it.uri == tree && it.isReadPermission }
    private fun cache(ctx: Context) = AtomicFile(File(ctx.noBackupFilesDir, "library-snapshot-v1.bin"))
    private fun readCache(ctx: Context, tree: Uri): Snapshot? = runCatching {
        cache(ctx).openRead().buffered().use { SnapshotStore.read(it,tree.toString()) }
    }.getOrNull()
    private fun writeCache(ctx: Context, tree: Uri, snap: Snapshot) {
        val file = cache(ctx)
        runCatching {
            val output = file.startWrite()
            try {
                SnapshotStore.write(output.buffered(),tree.toString(),snap)
                file.finishWrite(output)
            } catch(e:Exception) { file.failWrite(output); throw e }
        }.onFailure { AutoDiagnostics.w("LocalMusicStartup","Could not persist library snapshot") }
    }
    /**
     * Serve an existing snapshot without waiting behind a slow directory walk.
     * Cold processes load the last complete snapshot before any storage scan.
     */
    fun scan(ctx: Context, force: Boolean = false, done: (Result<Snapshot>) -> Unit) {
        if(force) { refresh(ctx,true,done); return }
        val app = ctx.applicationContext
        val tree = root(app)
        if(tree == null) { done(Result.failure(IllegalStateException("Choose your Music folder first"))); return }
        current(tree)?.let { snap ->
            readers.execute {
                if(root(app) != tree || !authorized(app,tree)) done(Result.failure(IllegalStateException("Library access changed")))
                else done(Result.success(snap))
            }
            return
        }
        executor.execute {
            done(runCatching {
                check(root(app) == tree && authorized(app,tree)) { "Choose your Music folder again" }
                current(tree)?.let { return@runCatching it }
                val start = SystemClock.elapsedRealtime()
                readCache(app,tree)?.let { cached ->
                    AutoDiagnostics.i("LocalMusicStartup","Snapshot loaded in " + (SystemClock.elapsedRealtime()-start) + " ms; " + cached.tracks.size + " tracks")
                    return@runCatching publish(app,tree,cached,false)
                }
                scanFresh(app,tree)
            })
        }
    }
    /** Revalidate in the background. Collapse simultaneous Activity/Service refresh requests. */
    fun refresh(ctx: Context, force: Boolean = false, done: (Result<Snapshot>) -> Unit = {}) {
        val app = ctx.applicationContext
        val tree = root(app)
        if(tree == null) { done(Result.failure(IllegalStateException("Choose your Music folder first"))); return }
        executor.execute {
            done(runCatching {
                check(root(app) == tree && authorized(app,tree)) { "Library access changed" }
                if(!force && lastFreshRoot == tree.toString() && SystemClock.elapsedRealtime()-lastFreshAt < 10_000) {
                    current(tree)?.let { return@runCatching it }
                }
                scanFresh(app,tree)
            })
        }
    }
    private fun scanFresh(ctx: Context, tree: Uri): Snapshot {
        val start = SystemClock.elapsedRealtime()
        val fresh = scanSync(ctx,tree)
        publish(ctx,tree,fresh,true)
        writeCache(ctx,tree,fresh)
        AutoDiagnostics.i("LocalMusicStartup","Library revalidated in " + (SystemClock.elapsedRealtime()-start) + " ms; " + fresh.tracks.size + " tracks")
        return fresh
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
            val directories = mutableListOf<Pair<String,String>>()
            resolver.query(children,columns,null,null,null)?.use { cursor ->
                while(cursor.moveToNext()) {
                    val docId=cursor.getString(0); val name=cursor.getString(1); val mime=cursor.getString(2)
                    val path = if(prefix.isEmpty()) name else "$prefix/$name"
                    if(name.startsWith(".")) continue
                    if(mime == DocumentsContract.Document.MIME_TYPE_DIR) directories.add(docId to path)
                    else files.add(FileEntry(path,DocumentsContract.buildDocumentUriUsingTree(tree,docId),cursor.getLong(3),cursor.getLong(4)))
                }
            } ?: error("Cannot read $prefix")
            directories.forEach { (docId,path) -> walk(docId,path) }
        }
        walk(DocumentsContract.getTreeDocumentId(tree),"")
        val cacheFile = File(ctx.cacheDir,"metadata.json")
        val old = runCatching { JSONObject(cacheFile.readText()) }.getOrDefault(JSONObject())
        val fresh = JSONObject()
        val music = files.filter { it.path.substringAfterLast('.').lowercase() in setOf("flac","mp3","m4a","aac","wav","ogg","opus","alac") }
        val unsorted = music.map { file ->
            val key = file.uri.toString()
            val opus = file.path.endsWith(".opus",true)
            val mp3 = file.path.endsWith(".mp3",true)
            val stamp = "${file.size}:${file.modified}" + when { opus -> ":opus1"; mp3 -> ":mp31"; else -> "" }
            var track: Track? = null
            var metadataRead = true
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
                    if(opus || file.path.endsWith(".flac",true)) {
                        val (tags,duration) = resolver.openInputStream(file.uri)!!.buffered().use { if(opus) LibraryCore.readOpus(it) else LibraryCore.readFlac(it) }
                        Track(file.path,key,tags,duration)
                    } else {
                        val retriever=MediaMetadataRetriever()
                        try {
                            retriever.setDataSource(ctx,file.uri)
                            val tags = mapOf("TITLE" to MediaMetadataRetriever.METADATA_KEY_TITLE,"ARTIST" to MediaMetadataRetriever.METADATA_KEY_ARTIST,
                                "ALBUM" to MediaMetadataRetriever.METADATA_KEY_ALBUM,"GENRE" to MediaMetadataRetriever.METADATA_KEY_GENRE)
                                .mapNotNull { (k,v) -> retriever.extractMetadata(v)?.let { k to listOf(it) } }.toMap()
                            // Preserve platform title/duration if the optional ID3 tag is corrupt.
                            val merged = tags.toMutableMap()
                            if (mp3) runCatching {
                                resolver.openInputStream(file.uri)!!.buffered().use { NativeCore.readId3(it) }
                            }.getOrNull()?.forEach { (k,v) -> merged.putIfAbsent(k,v) }
                            Track(file.path,key,merged,retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull()?:0)
                        } finally { retriever.release() }
                    }
                } catch(e:Exception) {
                    metadataRead = false
                    errors.add("${file.path}: metadata unavailable")
                    Track(file.path,key,emptyMap())
                }
            }
            val result = track!!
            val jsonTags = JSONObject()
            result.tags.forEach { (k,v) -> jsonTags.put(k, JSONArray(v)) }
            if(metadataRead) fresh.put(key,JSONObject().put("stamp",stamp).put("tags",jsonTags).put("duration",result.durationMs))
            result
        }
        val tracks=LibraryCore.orderedTracks(unsorted)
        runCatching { cacheFile.writeText(fresh.toString()) }
        val images=NativeCore.call<List<Int>>("image_indices","paths" to files.map(FileEntry::path))
            .map(files::get).map { PlaylistArt(it.path,it.uri.toString(),it.modified,it.size) }
        val filePlaylists = files.filter { it.path.endsWith(".m3u",true)||it.path.endsWith(".m3u8",true) }.mapNotNull { f ->
            try {
                val content=resolver.openInputStream(f.uri)!!.bufferedReader(Charsets.UTF_8).use { it.readText() }
                LibraryCore.playlist(f.path.substringAfterLast('/').substringBeforeLast('.'),f.path,content,tracks)
                    .copy(artwork=PlaylistArtworkMatcher.find(f.path,images),monoArtwork=PlaylistArtworkMatcher.findMono(f.path,images))
            } catch(e:Exception) { errors.add("${f.path}: unreadable playlist"); null }
        }.sortedBy { it.name.lowercase() }
        val generated = LibraryCore.generated(tracks,filePlaylists.map(MusicList::name))
        return Snapshot(tracks,filePlaylists+generated,errors)
    }

    fun item(track:Track): MediaItem = MediaItem.Builder().setMediaId(track.uri).setUri(track.uri)
        .setMediaMetadata(MediaMetadata.Builder().setTitle(track.title).setArtist(track.artist).setAlbumTitle(track.album).setArtworkUri(Artwork.uri(track)).setIsPlayable(true).setIsBrowsable(false).setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC).build()).build()
}
