package com.mrdex.companion.ui.screens

import android.Manifest
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.DocumentsContract
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.files.MediaStoreFiles
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard

@Composable
fun FilesScreen(container: AppContainer) {
    val context = LocalContext.current
    val roots by container.roots.roots.collectAsStateWithLifecycle()
    var refresh by remember { mutableIntStateOf(0) }

    val folderPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri: Uri? ->
        if (uri != null) {
            val flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            try {
                context.contentResolver.takePersistableUriPermission(uri, flags)
            } catch (e: SecurityException) {
                // Some providers only offer read access; fall back to read-only.
                try {
                    context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
                } catch (e2: SecurityException) {
                    return@rememberLauncherForActivityResult
                }
            }
            val docId = DocumentsContract.getTreeDocumentId(uri)
            val label = docId.substringAfter(':', docId).ifEmpty { "Internal storage" }
            container.roots.add(label, uri.toString())
        }
    }

    val mediaPermissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        refresh++
    }

    ScreenColumn("File access") {
        SectionCard("Shared folders") {
            Text(
                "The computer can only see folders you add here. You choose each folder with Android's own picker and can remove it at any time.",
                style = MaterialTheme.typography.bodySmall,
            )
            if (roots.isEmpty()) Text("No folders are shared.")
            roots.forEach { root ->
                Text(root.label, style = MaterialTheme.typography.titleSmall)
                OutlinedButton(onClick = {
                    try {
                        context.contentResolver.releasePersistableUriPermission(
                            Uri.parse(root.treeUri),
                            Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
                        )
                    } catch (e: SecurityException) {
                        // permission was already gone
                    }
                    container.roots.remove(root.id)
                }) { Text("Stop sharing \"${root.label}\"") }
            }
            Button(onClick = { folderPicker.launch(null) }) { Text("Share a folder") }
        }

        SectionCard("Photos, videos and music") {
            Text(
                "Optional and read-only. MrDeX asks Android for this access only when you tap Allow.",
                style = MaterialTheme.typography.bodySmall,
            )
            // Re-read after a permission dialog closes (`refresh` changes) or the screen is recreated.
            val mediaStatus = remember(refresh) { MediaStoreFiles.Kind.entries.map { it to container.media.hasAccess(it) } }
            mediaStatus.forEach { (kind, granted) ->
                Text("${kind.label}: ${if (granted) "allowed" else "not allowed"}")
            }
            Button(onClick = {
                val permissions = if (Build.VERSION.SDK_INT >= 33) {
                    arrayOf(
                        Manifest.permission.READ_MEDIA_IMAGES,
                        Manifest.permission.READ_MEDIA_VIDEO,
                        Manifest.permission.READ_MEDIA_AUDIO,
                    )
                } else {
                    arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
                }
                mediaPermissionLauncher.launch(permissions)
            }) { Text("Allow media access") }
            OutlinedButton(onClick = {
                context.startActivity(
                    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null)),
                )
            }) { Text("Review or remove in Android settings") }
        }

        SectionCard("What the computer may do") {
            Text(
                "Adding, renaming and deleting files are controlled by switches on the Privacy screen (More tab). Deleting is off by default.",
                style = MaterialTheme.typography.bodySmall,
            )
        }
    }
}
