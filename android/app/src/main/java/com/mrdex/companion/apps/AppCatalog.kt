package com.mrdex.companion.apps

import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.os.Build
import android.util.Base64
import androidx.core.graphics.drawable.toBitmap
import com.mrdex.companion.protocol.PathRules
import com.mrdex.companion.protocol.RpcException
import com.mrdex.companion.protocol.jsonOf
import com.mrdex.companion.protocol.optLong
import com.mrdex.companion.protocol.reqString
import kotlinx.serialization.json.JsonObject
import java.io.ByteArrayOutputStream

/**
 * Lists apps that have a launcher entry. Package visibility is limited to the launcher intent declared in
 * the manifest <queries>; QUERY_ALL_PACKAGES is not used. Nothing here can install, remove or modify apps.
 */
class AppCatalog(private val context: Context) {

    fun list(): JsonObject {
        val pm = context.packageManager
        val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
        val resolved = if (Build.VERSION.SDK_INT >= 33) {
            pm.queryIntentActivities(launcher, PackageManager.ResolveInfoFlags.of(0L))
        } else {
            @Suppress("DEPRECATION")
            pm.queryIntentActivities(launcher, 0)
        }
        val seen = HashSet<String>()
        val apps = ArrayList<JsonObject>()
        for (info in resolved) {
            val pkg = info.activityInfo.packageName
            if (pkg == context.packageName || !PathRules.isValidPackageName(pkg) || !seen.add(pkg)) continue
            val pkgInfo = try {
                pm.getPackageInfo(pkg, 0)
            } catch (e: PackageManager.NameNotFoundException) {
                continue
            }
            val appInfo = info.activityInfo.applicationInfo
            apps.add(
                jsonOf(
                    "package" to pkg,
                    "label" to info.loadLabel(pm).toString().take(100),
                    "versionName" to (pkgInfo.versionName ?: ""),
                    "versionCode" to pkgInfo.longVersionCode,
                    "category" to categoryName(appInfo.category),
                    "systemApp" to ((appInfo.flags and ApplicationInfo.FLAG_SYSTEM) != 0),
                ),
            )
        }
        apps.sortBy { (it["label"] as? kotlinx.serialization.json.JsonPrimitive)?.content?.lowercase() ?: "" }
        return jsonOf("apps" to apps)
    }

    fun icon(args: JsonObject): JsonObject {
        val pkg = args.reqString("package", 255)
        if (!PathRules.isValidPackageName(pkg)) throw RpcException("bad_request", "Invalid package name")
        val size = args.optLong("sizePx", 96).coerceIn(32, 192).toInt()
        val pm = context.packageManager
        // Only launchable apps are exposed, matching what list() returns.
        if (pm.getLaunchIntentForPackage(pkg) == null) throw RpcException("not_found", "App not found")
        val bitmap = try {
            pm.getApplicationIcon(pkg).toBitmap(size, size)
        } catch (e: PackageManager.NameNotFoundException) {
            throw RpcException("not_found", "App not found")
        }
        val png = ByteArrayOutputStream().also { bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
        return jsonOf("pngBase64" to Base64.encodeToString(png, Base64.NO_WRAP))
    }

    private fun categoryName(category: Int): String = when (category) {
        ApplicationInfo.CATEGORY_GAME -> "game"
        ApplicationInfo.CATEGORY_AUDIO -> "audio"
        ApplicationInfo.CATEGORY_VIDEO -> "video"
        ApplicationInfo.CATEGORY_IMAGE -> "image"
        ApplicationInfo.CATEGORY_SOCIAL -> "social"
        ApplicationInfo.CATEGORY_NEWS -> "news"
        ApplicationInfo.CATEGORY_MAPS -> "maps"
        ApplicationInfo.CATEGORY_PRODUCTIVITY -> "productivity"
        else -> "other"
    }
}
