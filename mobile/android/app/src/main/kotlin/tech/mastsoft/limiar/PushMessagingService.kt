package tech.mastsoft.limiar

import com.google.firebase.messaging.FirebaseMessagingService
import com.google.firebase.messaging.RemoteMessage

/** Com o app fechado ou atrás, quem mostra a notificação é a própria biblioteca. Nada vai para log. */
class PushMessagingService : FirebaseMessagingService() {
    override fun onCreate() {
        super.onCreate()
        PushConfig.start(this)
    }

    /** App aberto: não mostra nada, o app relê os convites. */
    override fun onMessageReceived(message: RemoteMessage) = PushChannel.notifyDart("received")

    override fun onNewToken(token: String) = PushChannel.notifyDart("tokenChanged")
}
