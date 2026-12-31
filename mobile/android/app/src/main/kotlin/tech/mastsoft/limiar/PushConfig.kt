package tech.mastsoft.limiar

import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.os.Build
import com.google.firebase.FirebaseApp
import com.google.firebase.FirebaseOptions
import com.google.firebase.messaging.FirebaseMessaging

/** Firebase iniciado à mão, com os valores do build. Sem eles, o push não existe. */
object PushConfig {
    fun ready(context: Context): Boolean = context.getString(R.string.limiar_fcm_app_id).isNotEmpty()

    fun messaging(context: Context): FirebaseMessaging? {
        if (!start(context)) return null
        return FirebaseMessaging.getInstance()
    }

    fun start(context: Context): Boolean {
        if (!ready(context)) return false
        val app = context.applicationContext
        if (FirebaseApp.getApps(app).isEmpty()) {
            val appId = app.getString(R.string.limiar_fcm_app_id)
            FirebaseApp.initializeApp(
                app,
                FirebaseOptions.Builder()
                    .setProjectId(app.getString(R.string.limiar_fcm_project_id))
                    .setApplicationId(appId)
                    // `1:<número do projeto>:android:<hash>`
                    .setGcmSenderId(appId.split(":")[1])
                    .setApiKey(app.getString(R.string.limiar_fcm_api_key))
                    .build(),
            )
        }
        return true
    }

    fun createChannel(context: Context) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        // o convite vale poucos minutos: importância alta
        context.getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(
                context.getString(R.string.push_channel_id),
                context.getString(R.string.push_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ),
        )
    }
}
