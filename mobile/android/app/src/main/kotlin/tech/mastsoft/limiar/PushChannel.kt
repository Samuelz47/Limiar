package tech.mastsoft.limiar

import android.Manifest
import android.app.Activity
import android.app.NotificationManager
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import com.google.android.gms.tasks.Task
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel

/**
 * Push de convite (docs/03 §3.11.3): permissão, token e toque. Só age quando o Dart chama; sem os
 * valores do Firebase no build responde "unavailable". Token e carga nunca vão para log.
 */
class PushChannel(private val activity: Activity) {
    private var channel: MethodChannel? = null
    private var tap: Map<String, String?>? = null
    private var asking: MethodChannel.Result? = null

    fun register(messenger: BinaryMessenger) {
        channel = MethodChannel(messenger, NAME).also { it.setMethodCallHandler(::handle) }
        current = this
    }

    fun unregister() {
        channel?.setMethodCallHandler(null)
        channel = null
        if (current === this) current = null
    }

    /** Abertura ou volta pelo toque. O Dart busca a carga quando a idade e a sessão estiverem prontas. */
    fun onIntent(intent: Intent?) {
        if (intent == null || !PushConfig.ready(activity)) return
        // reaberto pela lista de recentes: é o toque antigo
        if (intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
        val payload = try {
            val extras = intent.extras ?: return
            @Suppress("DEPRECATION")
            PushTapRule.payload(extras.keySet().associateWith { extras.get(it) })
        } catch (_: RuntimeException) {
            null // outro app pode mandar extras ilegíveis
        } ?: return
        tap = payload
        channel?.invokeMethod("tapped", null)
    }

    private fun handle(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            "permission" -> result.success(permission())
            "requestPermission" -> request(result)
            "openSettings" -> result.success(openSettings())
            "token" -> {
                val messaging = PushConfig.messaging(activity) ?: return result.success(null)
                PushConfig.createChannel(activity)
                messaging.token.answer(result) {
                    mapOf("token" to it.result, "environment" to "production")
                }
            }
            "deleteToken" -> {
                val messaging = PushConfig.messaging(activity) ?: return result.success(true)
                messaging.deleteToken().answer(result) { true }
            }
            "takeTap" -> {
                result.success(tap)
                tap = null
            }
            else -> result.notImplemented()
        }
    }

    private fun <T> Task<T>.answer(result: MethodChannel.Result, value: (Task<T>) -> Any?) {
        addOnCompleteListener { result.success(if (it.isSuccessful) value(it) else null) }
    }

    private fun permission(): String {
        if (!PushConfig.ready(activity)) return "unavailable"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && !hasPermission()) {
            return if (preferences().getBoolean(ASKED, false)) "denied" else "notDetermined"
        }
        val manager = activity.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        if (!manager.areNotificationsEnabled()) return "denied"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val invites = manager.getNotificationChannel(activity.getString(R.string.push_channel_id))
            if (invites?.importance == NotificationManager.IMPORTANCE_NONE) return "denied"
        }
        return "granted"
    }

    private fun hasPermission(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            activity.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) ==
            PackageManager.PERMISSION_GRANTED

    private fun request(result: MethodChannel.Result) {
        if (!PushConfig.ready(activity) || hasPermission() || asking != null ||
            Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU
        ) {
            return result.success(permission())
        }
        asking = result
        activity.requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST)
    }

    fun onPermissionResult(requestCode: Int, grantResults: IntArray) {
        if (requestCode != REQUEST) return
        // vazio: o pedido foi interrompido, não respondido
        if (grantResults.isNotEmpty()) preferences().edit().putBoolean(ASKED, true).apply()
        asking?.success(permission())
        asking = null
    }

    private fun preferences() = activity.getSharedPreferences("limiar_push", Context.MODE_PRIVATE)

    private fun openSettings(): Boolean {
        val intent = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                .putExtra(Settings.EXTRA_APP_PACKAGE, activity.packageName)
        } else {
            Intent(
                Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.fromParts("package", activity.packageName, null),
            )
        }
        return try {
            activity.startActivity(intent)
            true
        } catch (_: ActivityNotFoundException) {
            false
        }
    }

    companion object {
        private const val NAME = "limiar/push"
        private const val ASKED = "asked"
        private const val REQUEST = 7313

        /** Só na thread principal. */
        private var current: PushChannel? = null

        /** Do serviço, em outra thread. Com o app fechado não há a quem avisar. */
        fun notifyDart(event: String) {
            Handler(Looper.getMainLooper()).post { current?.channel?.invokeMethod(event, null) }
        }
    }
}
