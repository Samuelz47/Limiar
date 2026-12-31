package tech.mastsoft.limiar

import android.content.Intent
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine

class MainActivity : FlutterActivity() {
    private val push = PushChannel(this)
    private val inviteQr = InviteQrChannel(this)
    private val inviteLinks = InviteLinkChannel()

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        AudioChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        AgeSignalChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        ShareChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        StoreAccountChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        inviteQr.register(flutterEngine.dartExecutor.binaryMessenger)
        inviteLinks.register(flutterEngine.dartExecutor.binaryMessenger)
        inviteLinks.onIntent(intent)
        push.register(flutterEngine.dartExecutor.binaryMessenger)
        push.onIntent(intent)
    }

    override fun cleanUpFlutterEngine(flutterEngine: FlutterEngine) {
        inviteQr.unregister()
        inviteLinks.unregister()
        push.unregister()
        super.cleanUpFlutterEngine(flutterEngine)
    }

    override fun onPause() {
        inviteQr.onPause()
        super.onPause()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        inviteLinks.onIntent(intent)
        push.onIntent(intent)
    }

    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        push.onPermissionResult(requestCode, grantResults)
        inviteQr.onPermissionResult(requestCode, grantResults)
    }
}
