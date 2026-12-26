package uk.rob.localmusic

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
    private fun key(uri:String,pixels:Int) = "$uri@$pixels"
    fun id(uri:String):String = MessageDigest.getInstance("SHA-256").digest(uri.toByteArray()).joinToString(""){"%02x".format(it)}
    fun uri(track:Track):Uri = Uri.parse("content://uk.rob.localmusic.artwork/${id(track.uri)}")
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
        val bitmap=runCatching {
            val retriever=MediaMetadataRetriever()
            try {
                retriever.setDataSource(ctx,Uri.parse(source))
                val bytes=retriever.embeddedPicture ?: return@runCatching null
                val bounds=BitmapFactory.Options().apply{inJustDecodeBounds=true}
                BitmapFactory.decodeByteArray(bytes,0,bytes.size,bounds)
                var sample=1
                while(maxOf(bounds.outWidth,bounds.outHeight)/sample > pixels*2)sample *=2
                val decoded=BitmapFactory.decodeByteArray(bytes,0,bytes.size,BitmapFactory.Options().apply{inSampleSize=sample})
                    ?: return@runCatching null
                val scale=pixels.toFloat()/maxOf(decoded.width,decoded.height)
                if(scale<1)Bitmap.createScaledBitmap(decoded,(decoded.width*scale).toInt().coerceAtLeast(1),(decoded.height*scale).toInt().coerceAtLeast(1),true)
                else decoded
            } finally {retriever.release()}
        }.getOrNull()
        if(bitmap!=null) cache.put(k,bitmap) else missing.put(k,true)
        return bitmap
    }
    fun clear(){cache.evictAll();missing.evictAll()}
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
        val id=uri.lastPathSegment?.takeIf{it.matches(Regex("[0-9a-f]{64}"))}?:throw FileNotFoundException()
        val track=MusicRepository.snapshot?.artworkIndex?.get(id)?:throw FileNotFoundException()
        val folder=File(ctx.cacheDir,"car-art").apply{mkdirs()}
        val cached=File(folder,"$id.png")
        synchronized(this) {
            if(!cached.exists()) {
                val bitmap=Artwork.read(ctx,track.uri,320) ?: Bitmap.createBitmap(320,320,Bitmap.Config.ARGB_8888).also { b ->
                    ctx.getDrawable(R.drawable.art_placeholder)?.let{d->d.setBounds(0,0,320,320);d.draw(Canvas(b))}
                }
                cached.outputStream().use{bitmap.compress(Bitmap.CompressFormat.PNG,100,it)}
            }
        }
        return ParcelFileDescriptor.open(cached,ParcelFileDescriptor.MODE_READ_ONLY)
    }
}
