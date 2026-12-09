package com.sevenpi.app.ui.chat

import android.content.ActivityNotFoundException
import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.OpenableColumns
import androidx.core.content.FileProvider
import com.sevenpi.app.data.ChatApi
import com.sevenpi.app.data.ChatMessage
import okhttp3.MediaType
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.RequestBody
import okio.BufferedSink
import okio.source
import java.io.File

/** The chat service refuses files over 25 MB, and runnable file types. */
const val MaxAttachmentBytes = 25L * 1024 * 1024

data class PickedFile(val uri: Uri, val name: String, val size: Long, val contentType: String?)

fun describePicked(context: Context, uri: Uri): PickedFile {
    var name = "file"
    var size = -1L
    context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cursor ->
        if (cursor.moveToFirst()) {
            cursor.getString(0)?.let { name = it }
            if (!cursor.isNull(1)) size = cursor.getLong(1)
        }
    }
    return PickedFile(uri, name, size, context.contentResolver.getType(uri))
}

/** Streams the picked file straight from its content URI into the upload. */
class UriRequestBody(
    private val resolver: ContentResolver,
    private val file: PickedFile,
) : RequestBody() {
    override fun contentType(): MediaType? = (file.contentType ?: "application/octet-stream").toMediaTypeOrNull()
    override fun contentLength(): Long = file.size
    override fun writeTo(sink: BufferedSink) {
        resolver.openInputStream(file.uri)?.source()?.use { sink.writeAll(it) }
            ?: throw java.io.IOException("The file could not be read.")
    }
}

/** Downloads (once, then reuses) and opens an attachment in another app. Returns an error message or null. */
suspend fun openAttachment(context: Context, api: ChatApi, message: ChatMessage): String? {
    val id = message.attachmentId ?: return null
    val safeName = safeFileName(message.attachmentName)
    val target = File(context.cacheDir, "attachments/$id/$safeName")
    if (!target.exists() || target.length() == 0L) {
        try {
            api.download(id, target)
        } catch (e: Exception) {
            return e.message ?: "Couldn't download the file."
        }
    }
    return viewFile(context, target, message.attachmentContentType)
}

/** Characters Android file names can't hold. */
fun safeFileName(name: String?): String = (name?.ifBlank { null } ?: "file").replace(Regex("[\\\\/:*?\"<>|]"), "_")

/** Opens a downloaded file (under the cache's attachments/ folder) in another app. Returns an error message or null. */
fun viewFile(context: Context, target: File, contentType: String?): String? {
    val uri = FileProvider.getUriForFile(context, context.packageName + ".files", target)
    val type = contentType?.takeIf { it.isNotBlank() && it != "application/octet-stream" }
        ?: android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(target.extension.lowercase())
        ?: "*/*"
    val view = Intent(Intent.ACTION_VIEW).setDataAndType(uri, type).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    return try {
        context.startActivity(Intent.createChooser(view, target.name).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        null
    } catch (_: ActivityNotFoundException) {
        "No app on this phone can open ${target.name}."
    }
}
