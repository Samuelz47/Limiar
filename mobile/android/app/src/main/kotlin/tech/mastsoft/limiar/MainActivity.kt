package tech.mastsoft.limiar

import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine

class MainActivity : FlutterActivity() {
    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        AudioChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        AgeSignalChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        ShareChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
        StoreAccountChannel(this).register(flutterEngine.dartExecutor.binaryMessenger)
    }
}
