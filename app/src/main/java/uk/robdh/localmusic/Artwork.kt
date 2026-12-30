package uk.robdh.localmusic

import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.pm.ApplicationInfo
import android.os.Binder
import android.os.Process
import android.database.Cursor
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.util.LruCache
import java.io.File
import java.io.FileNotFoundException
import java.security.MessageDigest
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

object Artwork {
    private val main = Handler(Looper.getMainLooper())
    private val pool = ThreadPoolExecutor(2,2,15L,TimeUnit.SECONDS,ArrayBlockingQueue(64),ThreadPoolExecutor.DiscardOldestPolicy())
    private val cache = object : LruCache<String,Bitmap>(24*1024*1024) {
        override fun sizeOf(key:String, value:Bitmap) = value.allocationByteCount
    }
    private val missing = LruCache<String,Boolean>(2500)
    private val folderFiles = LruCache<String,List<Uri>>(2000)
    private fun key(uri:String,pixels:Int) = "$uri@$pixels"
    fun id(uri:String):String = MessageDigest.getInstance("SHA-256").digest(uri.toByteArray()).joinToString(""){"%02x".format(it)}
    fun uri(track:Track):Uri = Uri.parse("content://uk.robdh.localmusic.artwork/v2/${id(track.uri)}")
    fun libraryUri():Uri = Uri.parse("content://uk.robdh.localmusic.artwork/library/v1")
    fun tabUri(library:Boolean,art:PlaylistArt?=null):Uri = Uri.parse(
        "content://uk.robdh.localmusic.artwork/tab/v2/"+(if(library)"library" else art?.let{id(it.cacheKey)} ?: "playlist"))
    fun load(ctx:Context, source:String, pixels:Int, done:(Bitmap?)->Unit) {
        val k=key(source,pixels)
        cache.get(k)?.let{done(it);return}
        if(missing.get(k)==true){done(null);return}
        pool.execute{
            val bmp=read(ctx.applicationContext,source,pixels)
            main.post{done(bmp)}
        }
    }
    fun read(ctx:Context,source:String,pixels:Int):Bitmap? {
        val k=key(source,pixels)
        cache.get(k)?.let{return it}
        if(missing.get(k)==true)return null
        val uri=runCatching { Uri.parse(source) }.getOrNull() ?: return null
        val bitmap=embedded(ctx,uri,pixels) ?: folderArtwork(ctx,uri,pixels)
        if(bitmap!=null) cache.put(k,bitmap) else missing.put(k,true)
        return bitmap
    }

    private fun embedded(ctx:Context,source:Uri,pixels:Int):Bitmap? = runCatching {
        val retriever=MediaMetadataRetriever()
        try {
            retriever.setDataSource(ctx,source)
            val bytes=retriever.embeddedPicture ?: return@runCatching null
            decode(pixels) { options -> BitmapFactory.decodeByteArray(bytes,0,bytes.size,options) }
        } finally { retriever.release() }
    }.getOrNull()

    private fun decode(pixels:Int, read:(BitmapFactory.Options)->Bitmap?):Bitmap? {
        val bounds=BitmapFactory.Options().apply{inJustDecodeBounds=true}
        read(bounds)
        val edge=maxOf(bounds.outWidth,bounds.outHeight)
        if(edge<=0)return null
        val requested=pixels.coerceAtLeast(1)
        var sample=1
        while(edge.toLong()/sample > requested.toLong()*2)sample *= 2
        val decoded=read(BitmapFactory.Options().apply{inSampleSize=sample}) ?: return null
        val scale=requested.toFloat()/maxOf(decoded.width,decoded.height)
        return if(scale<1)Bitmap.createScaledBitmap(decoded,(decoded.width*scale).toInt().coerceAtLeast(1),(decoded.height*scale).toInt().coerceAtLeast(1),true)
        else decoded
    }

    /** Resolve real filenames under the same SAF grant, not arbitrary filesystem paths. */
    private fun folderArtwork(ctx:Context,track:Uri,pixels:Int):Bitmap? {
        val tree=MusicRepository.root(ctx) ?: return null
        if(tree.authority!="com.android.externalstorage.documents" || track.authority!=tree.authority)return null
        if(!ctx.contentResolver.persistedUriPermissions.any { it.uri==tree && it.isReadPermission })return null
        return runCatching {
            val rootId=DocumentsContract.getTreeDocumentId(tree)
            if(DocumentsContract.getTreeDocumentId(track)!=rootId)return@runCatching null
            val trackId=DocumentsContract.getDocumentId(track)
            for(folder in ArtworkCandidates.directories(rootId,trackId)) {
                for(cover in covers(ctx,tree,folder)) {
                    val coverKey=key(cover.toString(),pixels)
                    cache.get(coverKey)?.let { return@runCatching it }
                    if(missing.get(coverKey)==true)continue
                    val bitmap=runCatching {
                        decode(pixels) { options ->
                            ctx.contentResolver.openInputStream(cover)?.use { BitmapFactory.decodeStream(it,null,options) }
                        }
                    }.getOrNull()
                    if(bitmap!=null) {
                        cache.put(coverKey,bitmap)
                        return@runCatching bitmap
                    }
                    missing.put(coverKey,true)
                }
            }
            null
        }.getOrNull()
    }

    private fun covers(ctx:Context,tree:Uri,folderId:String):List<Uri> {
        val k=tree.toString()+"|"+folderId
        folderFiles.get(k)?.let{return it}
        val result=mutableListOf<Pair<Int,Uri>>()
        val columns=arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID,DocumentsContract.Document.COLUMN_DISPLAY_NAME)
        val children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,folderId)
        ctx.contentResolver.query(children,columns,null,null,null)?.use { cursor ->
            while(cursor.moveToNext()) {
                val childId=cursor.getString(0) ?: continue
                val rank=ArtworkCandidates.rank(cursor.getString(1) ?: continue) ?: continue
                if(ArtworkCandidates.isDirectChild(folderId,childId))
                    result+=rank to DocumentsContract.buildDocumentUriUsingTree(tree,childId)
            }
        } ?: return emptyList()
        return result.sortedWith(compareBy<Pair<Int,Uri>> { it.first }.thenBy { it.second.toString() })
            .map{it.second}.also{folderFiles.put(k,it)}
    }

    /** Playlist artwork is separate from track art, keyed by the indexed sidecar's revision. */
    fun playlistUri(art:PlaylistArt):Uri =
        Uri.parse("content://uk.robdh.localmusic.artwork/playlist/v1/${id(art.cacheKey)}")

    fun loadPlaylist(ctx:Context,art:PlaylistArt,pixels:Int,done:(Bitmap?)->Unit) {
        val k=key("playlist:"+art.cacheKey,pixels)
        cache.get(k)?.let{done(it);return}
        if(missing.get(k)==true){done(null);return}
        pool.execute {
            val bitmap=readPlaylist(ctx.applicationContext,art,pixels)
            main.post { done(bitmap) }
        }
    }

    fun readPlaylist(ctx:Context,art:PlaylistArt,pixels:Int):Bitmap? {
        val k=key("playlist:"+art.cacheKey,pixels)
        cache.get(k)?.let{return it}
        if(missing.get(k)==true)return null
        val bitmap=runCatching {
            val tree=MusicRepository.root(ctx) ?: return@runCatching null
            val source=Uri.parse(art.uri)
            if(source.authority!=tree.authority || DocumentsContract.getTreeDocumentId(source)!=DocumentsContract.getTreeDocumentId(tree))
                return@runCatching null
            if(!ctx.contentResolver.persistedUriPermissions.any { it.uri==tree && it.isReadPermission })return@runCatching null
            decode(pixels) { options ->
                ctx.contentResolver.openInputStream(source)?.use { BitmapFactory.decodeStream(it,null,options) }
            }
        }.getOrNull()
        if(bitmap!=null)cache.put(k,bitmap) else missing.put(k,true)
        return bitmap
    }

    fun clear(){cache.evictAll();missing.evictAll();folderFiles.evictAll()}
}

/** The platform issues artwork reads independently of a media-browser connection.
 * Only the app and the installed system Android Auto/System UI packages may read indexed thumbnails.
 */
object MediaHostAccess {
    private val hosts=setOf("com.google.android.projection.gearhead","com.android.systemui")
    fun isKnownSystemHost(ctx:Context,uid:Int,pkg:String?):Boolean {
        if(uid==Process.myUid())return true
        if(pkg !in hosts)return false
        return runCatching {
            val info=ctx.packageManager.getApplicationInfo(pkg!!,0)
            info.uid==uid && info.flags and (ApplicationInfo.FLAG_SYSTEM or ApplicationInfo.FLAG_UPDATED_SYSTEM_APP)!=0
        }.getOrDefault(false)
    }
}

class ArtworkProvider : ContentProvider() {
    override fun onCreate()=true
    override fun getType(uri:Uri)="image/png"
    override fun query(uri:Uri,projection:Array<out String>?,selection:String?,selectionArgs:Array<out String>?,sortOrder:String?):Cursor?=null
    override fun insert(uri:Uri,values:ContentValues?):Uri?=throw UnsupportedOperationException()
    override fun delete(uri:Uri,selection:String?,selectionArgs:Array<out String>?):Int=throw UnsupportedOperationException()
    override fun update(uri:Uri,values:ContentValues?,selection:String?,selectionArgs:Array<out String>?):Int=throw UnsupportedOperationException()
    override fun openFile(uri:Uri,mode:String):ParcelFileDescriptor {
        if(mode!="r")throw FileNotFoundException("Read only")
        val ctx=context?:throw FileNotFoundException()
        if(!MediaHostAccess.isKnownSystemHost(ctx,Binder.getCallingUid(),callingPackage))
            throw SecurityException("Only authorized media hosts can read artwork")
        // Legacy Android Auto root tabs tint the alpha mask, not the colours.
        if(uri.pathSegments.size==3 && uri.pathSegments[0]=="tab" && uri.pathSegments[1]=="v2") {
            val kind=uri.pathSegments[2]
            val art=when {
                kind=="library" || kind=="playlist"->null
                kind.matches(Regex("[0-9a-f]{64}"))->MusicRepository.snapshot?.monoArtworkIndex?.get(kind)
                    ?: throw FileNotFoundException()
                else->throw FileNotFoundException()
            }
            val resource=if(kind=="library")R.drawable.car_tab_library else R.drawable.car_tab_playlist
            val identity=Binder.clearCallingIdentity()
            try {
                val file=File(ctx.cacheDir,"car-tab-v2-$kind.png")
                synchronized(this) {
                    if(!file.exists()) {
                        val image=Bitmap.createBitmap(96,96,Bitmap.Config.ARGB_8888)
                        val canvas=Canvas(image)
                        val source=art?.let{Artwork.readPlaylist(ctx,it,96)}
                        val usable=source?.let { bitmap ->
                            val pixels=IntArray(bitmap.width*bitmap.height)
                            bitmap.getPixels(pixels,0,bitmap.width,0,0,bitmap.width,bitmap.height)
                            // Reject opaque rectangles (would become white squares) and blank icons.
                            pixels.count{(it ushr 24)<16} >= pixels.size/20 &&
                                pixels.count{(it ushr 24)>128} >= maxOf(1,pixels.size/100)
                        }==true
                        if(usable) {
                            val scale=96f/maxOf(source.width,source.height)
                            val w=source.width*scale; val h=source.height*scale
                            val paint=android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG or android.graphics.Paint.FILTER_BITMAP_FLAG)
                            paint.colorFilter=android.graphics.PorterDuffColorFilter(android.graphics.Color.WHITE,android.graphics.PorterDuff.Mode.SRC_IN)
                            canvas.drawBitmap(source,null,android.graphics.RectF((96-w)/2,(96-h)/2,(96+w)/2,(96+h)/2),paint)
                        } else {
                            val drawable=ctx.getDrawable(resource) ?: throw FileNotFoundException()
                            drawable.setBounds(0,0,96,96);drawable.draw(canvas)
                        }
                        // An unreadable custom sidecar may become readable later. Do not cache a fallback under its revision.
                        if(art!=null && !usable) {
                            val fallback=File(ctx.cacheDir,"car-tab-v2-playlist.png")
                            if(!fallback.exists())fallback.outputStream().use { image.compress(Bitmap.CompressFormat.PNG,100,it) }
                            return ParcelFileDescriptor.open(fallback,ParcelFileDescriptor.MODE_READ_ONLY)
                        }
                        file.outputStream().use { image.compress(Bitmap.CompressFormat.PNG,100,it) }
                    }
                }
                return ParcelFileDescriptor.open(file,ParcelFileDescriptor.MODE_READ_ONLY)
            } finally { Binder.restoreCallingIdentity(identity) }
        }
        // The same bundled Library vector is used by the handset, CAL and the
        // legacy browser; a versioned provider URI gives old hosts raster artwork.
        if(uri.pathSegments==listOf("library","v1")) {
            val identity=Binder.clearCallingIdentity()
            try {
                val file=File(ctx.cacheDir,"car-library-art-v1.png")
                synchronized(this) {
                    if(!file.exists()) {
                        val image=Bitmap.createBitmap(512,512,Bitmap.Config.ARGB_8888)
                        val drawable=ctx.getDrawable(R.drawable.car_library) ?: throw FileNotFoundException()
                        drawable.setBounds(0,0,512,512);drawable.draw(Canvas(image))
                        file.outputStream().use { image.compress(Bitmap.CompressFormat.PNG,100,it) }
                    }
                }
                return ParcelFileDescriptor.open(file,ParcelFileDescriptor.MODE_READ_ONLY)
            } finally { Binder.restoreCallingIdentity(identity) }
        }
        val id=uri.lastPathSegment?.takeIf{it.matches(Regex("[0-9a-f]{64}"))}?:throw FileNotFoundException()
        val snapshot=MusicRepository.snapshot?:throw FileNotFoundException()
        val playlist=uri.pathSegments.firstOrNull()=="playlist"
        val art=if(playlist) snapshot.playlistArtworkIndex[id] else null
        val track=if(playlist) null else snapshot.artworkIndex[id]
        if(art==null && track==null)throw FileNotFoundException()
        // Authorization is complete. Use the app's own persisted SAF grant when
        // retrieving the indexed track or its neighbouring cover from another provider.
        val identity=Binder.clearCallingIdentity()
        try {
            val folder=File(ctx.cacheDir,if(playlist) "car-playlist-art-v1" else "car-art-v2").apply{mkdirs()}
            var cached=File(folder,"$id.png")
            synchronized(this) {
                if(!cached.exists()) {
                    val bitmap=if(art!=null) Artwork.readPlaylist(ctx,art,512) else Artwork.read(ctx,track!!.uri,320)
                    if(bitmap!=null)cached.outputStream().use{bitmap.compress(Bitmap.CompressFormat.PNG,100,it)}
                    else {
                        // A common placeholder, not a permanently cached per-track miss.
                        cached=File(folder,"placeholder.png")
                        if(!cached.exists()) {
                            val placeholder=Bitmap.createBitmap(320,320,Bitmap.Config.ARGB_8888).also { b ->
                                ctx.getDrawable(if(playlist)R.drawable.car_playlist else R.drawable.art_placeholder)?.let{d->d.setBounds(0,0,320,320);d.draw(Canvas(b))}
                            }
                            cached.outputStream().use{placeholder.compress(Bitmap.CompressFormat.PNG,100,it)}
                        }
                    }
                }
            }
            return ParcelFileDescriptor.open(cached,ParcelFileDescriptor.MODE_READ_ONLY)
        } finally { Binder.restoreCallingIdentity(identity) }
    }
}
