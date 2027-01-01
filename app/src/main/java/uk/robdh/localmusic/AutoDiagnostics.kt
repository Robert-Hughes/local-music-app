package uk.robdh.localmusic

import android.app.Application
import android.os.Build
import android.os.Process
import android.os.SystemClock
import android.util.Log
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/** A process-local writer; all file operations are confined to its single worker. */
internal class DiagnosticFileRing(
    private val directory: File,
    private val maxBytes: Long = 256 * 1024,
    private val fileCount: Int = 4
) {
    init { require(maxBytes > 0 && fileCount > 0) }

    private fun file(index: Int) = File(directory, if (index == 0) "auto.log" else "auto.log.$index")

    fun append(line: String) {
        val data = (line + "\n").toByteArray(Charsets.UTF_8)
        if (data.size > maxBytes) return
        if (!directory.isDirectory && !directory.mkdirs() && !directory.isDirectory)
            throw IOException("Cannot create diagnostics directory")
        val current = file(0)
        if (current.length() + data.size > maxBytes) {
            for (index in fileCount - 1 downTo 0) {
                val old = file(index)
                if (!old.exists()) continue
                if (index == fileCount - 1) {
                    if (!old.delete()) throw IOException("Diagnostic rotation delete failed")
                } else if (!old.renameTo(file(index + 1))) {
                    throw IOException("Diagnostic rotation rename failed")
                }
            }
        }
        current.appendBytes(data)
    }
}

class LocalMusicApplication : Application() {
    override fun onCreate() {
        super.onCreate()
        AutoDiagnostics.start(this)
    }
}

/**
 * Only explicit, privacy-reviewed diagnostics enter this ring (not arbitrary logcat).
 * Callers must not pass media names, paths, search text, tokens or exception messages.
 */
internal object AutoDiagnostics {
    const val AUTO = "LocalMusicAuto"
    const val STARTUP = "LocalMusicStartup"
    private const val STAGE_TIMEOUT_MS = 10_000L
    private val queuedDrops = AtomicInteger()
    private val warned = AtomicBoolean()
    private val worker = ThreadPoolExecutor(1, 1, 30, TimeUnit.SECONDS,
        ArrayBlockingQueue(256), { task -> Thread(task, "LocalMusicDiagnostics").apply { isDaemon = true } },
        { _, _ -> queuedDrops.incrementAndGet() }).apply { allowCoreThreadTimeOut(true) }
    private val watchdog = ScheduledThreadPoolExecutor(1) { task ->
        Thread(task, "LocalMusicDiagnosticTimeout").apply { isDaemon = true }
    }.apply {
        removeOnCancelPolicy = true
        setKeepAliveTime(30, TimeUnit.SECONDS)
        allowCoreThreadTimeOut(true)
    }
    private val initialized = AtomicBoolean()
    // Accessed only on the writer thread.
    private var ring: DiagnosticFileRing? = null

    fun start(app: Application) {
        // Application.onCreate runs before any of our activities or services.
        // Resolve the storage location once, entirely on the file worker.
        worker.execute {
            try {
                // Android 11+ enforces app-specific external storage isolation. ADB shell
                // can retrieve this directory on the owner's device without exporting a service.
                val directory = (if (Build.VERSION.SDK_INT >= 30) app.getExternalFilesDir("diagnostics") else null)
                    ?: File(app.noBackupFilesDir, "diagnostics")
                ring = DiagnosticFileRing(directory)
            } catch (_: Exception) {
                reportUnavailable()
            }
        }
        initialized.set(true)
        i(STARTUP, "Diagnostics process started; androidApi=${Build.VERSION.SDK_INT}")
    }

    fun d(tag: String, message: String) = write(Log.DEBUG, tag, message)
    fun i(tag: String, message: String) = write(Log.INFO, tag, message)
    fun w(tag: String, message: String) = write(Log.WARN, tag, message)
    fun e(tag: String, message: String, cause: Throwable) =
        write(Log.ERROR, tag, "$message; ${safeFailure(cause)}")

    internal fun safeFailure(cause: Throwable): String =
        generateSequence(cause) { next -> next.cause?.takeUnless { it === next } }
            .take(3).joinToString(" caused by ") { error ->
                // Exception messages can contain content URIs, file paths or arbitrary host data.
                error.javaClass.name + error.stackTrace.take(6).joinToString(
                    separator = " <- ", prefix = " at ") { "${it.className}.${it.methodName}:${it.lineNumber}" }
            }

    private fun write(priority: Int, tag: String, message: String) {
        val safe = message.replace('\r', ' ').replace('\n', ' ').take(4096)
        Log.println(priority, tag, safe)
        if (!initialized.get()) return
        val stamp = "${Instant.now()} elapsedMs=${SystemClock.elapsedRealtime()} pid=${Process.myPid()} $tag"
        val line = "$stamp ${when (priority) { Log.DEBUG -> "D"; Log.WARN -> "W"; Log.ERROR -> "E"; else -> "I" }} $safe"
        worker.execute {
            try {
                val destination = ring ?: return@execute
                val dropped = queuedDrops.getAndSet(0)
                if (dropped != 0) destination.append("$stamp W Diagnostics queue dropped $dropped events")
                destination.append(line)
            } catch (_: Exception) {
                reportUnavailable()
            }
        }
    }

    private fun reportUnavailable() {
        if (warned.compareAndSet(false, true))
            Log.w(AUTO, "Persistent diagnostics unavailable; logcat remains available")
    }

    /** A diagnostic timer, never cancels or changes the underlying operation. */
    class Stage internal constructor(private val label: String) {
        private val started = SystemClock.elapsedRealtime()
        private val done = AtomicBoolean()
        private val timer = watchdog.schedule({
            if (!done.get()) w(AUTO, "$label still pending after ${SystemClock.elapsedRealtime() - started} ms")
        }, STAGE_TIMEOUT_MS, TimeUnit.MILLISECONDS)

        init { d(AUTO, "$label started") }

        fun finish(outcome: String) {
            if (!done.compareAndSet(false, true)) return
            timer.cancel(false)
            i(AUTO, "$label $outcome after ${SystemClock.elapsedRealtime() - started} ms")
        }
    }

    fun stage(label: String) = Stage(label)
}
