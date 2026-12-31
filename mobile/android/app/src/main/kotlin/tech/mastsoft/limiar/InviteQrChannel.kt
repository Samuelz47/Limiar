package tech.mastsoft.limiar

import android.Manifest
import android.app.Activity
import android.app.Dialog
import android.content.pm.PackageManager
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView
import com.google.zxing.BarcodeFormat
import com.journeyapps.barcodescanner.BarcodeView
import com.journeyapps.barcodescanner.CameraPreview
import com.journeyapps.barcodescanner.DefaultDecoderFactory
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel

/** Lê só QR, sem criar arquivo. O Dart valida o texto antes de fechar o leitor. */
internal class InviteQrChannel(private val activity: Activity) {
    private var channel: MethodChannel? = null
    private var pending: MethodChannel.Result? = null
    private var dialog: Dialog? = null
    private var preview: BarcodeView? = null
    private var checking = false

    fun register(messenger: BinaryMessenger) {
        val created = MethodChannel(messenger, "limiar/invite_qr")
        channel = created
        created.setMethodCallHandler { call, result ->
            when {
                call.method != "scan" -> result.notImplemented()
                pending != null -> result.success(null)
                else -> {
                    pending = result
                    if (activity.checkSelfPermission(Manifest.permission.CAMERA) ==
                        PackageManager.PERMISSION_GRANTED
                    ) {
                        show()
                    } else {
                        activity.requestPermissions(arrayOf(Manifest.permission.CAMERA), CAMERA_REQUEST)
                    }
                }
            }
        }
    }

    fun onPermissionResult(requestCode: Int, grantResults: IntArray) {
        if (requestCode != CAMERA_REQUEST || pending == null) return
        when (grantResults.firstOrNull()) {
            PackageManager.PERMISSION_GRANTED -> show()
            null -> finish()
            else -> finish(error = "permissionDenied")
        }
    }

    private fun show() {
        if (activity.isFinishing || activity.isDestroyed) {
            finish()
            return
        }
        try {
            open()
        } catch (_: RuntimeException) {
            // Janela que já não existe ou câmera recusada pelo sistema: responde e solta tudo.
            finish(error = "cameraUnavailable")
        }
    }

    private fun open() {
        val scanner = BarcodeView(activity)
        val sheet = Dialog(activity)
        preview = scanner
        dialog = sheet

        val content = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            addView(TextView(activity).apply {
                setText(R.string.invite_qr_instruction)
                gravity = android.view.Gravity.CENTER
                minimumHeight = (48 * resources.displayMetrics.density).toInt()
            })
            addView(scanner, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
            addView(Button(activity).apply {
                setText(R.string.invite_qr_cancel)
                setOnClickListener { finish() }
            })
        }
        sheet.setContentView(content)
        // Vale para cancelar e para qualquer outro fechamento. O aviso chega depois, pela fila: só
        // conta se este ainda for o leitor aberto.
        sheet.setOnDismissListener { if (dialog === sheet) finish() }
        sheet.show()
        sheet.window?.setLayout(
            (activity.resources.displayMetrics.widthPixels * 0.9).toInt(),
            (activity.resources.displayMetrics.heightPixels * 0.65).toInt(),
        )

        scanner.decoderFactory = DefaultDecoderFactory(listOf(BarcodeFormat.QR_CODE))
        scanner.addStateListener(object : CameraPreview.StateListener {
            override fun previewSized() = Unit
            override fun previewStarted() = Unit
            override fun previewStopped() = Unit
            override fun cameraClosed() = Unit
            override fun cameraError(error: Exception) {
                if (preview === scanner) finish(error = "cameraUnavailable")
            }
        })
        scanner.decodeContinuous { barcode ->
            val candidate = barcode.text ?: return@decodeContinuous
            if (preview !== scanner || checking) return@decodeContinuous
            checking = true
            channel?.invokeMethod("candidate", candidate, object : MethodChannel.Result {
                override fun success(result: Any?) {
                    if (preview !== scanner) return
                    checking = false
                    if (result == true) finish(link = candidate)
                }

                override fun error(code: String, message: String?, details: Any?) = success(false)
                override fun notImplemented() = success(false)
            })
        }
        scanner.resume()
    }

    fun onPause() {
        if (dialog != null) finish()
    }

    fun unregister() {
        finish()
        channel?.setMethodCallHandler(null)
        channel = null
    }

    private fun finish(link: String? = null, error: String? = null) {
        val result = pending
        pending = null
        checking = false
        val scanner = preview
        preview = null
        val sheet = dialog
        dialog = null
        // Uma falha ao fechar não pode impedir a resposta nem os passos seguintes.
        runCatching { scanner?.stopDecoding() }
        runCatching { scanner?.pause() }
        runCatching { sheet?.dismiss() }
        if (error != null) result?.error(error, null, null) else result?.success(link)
    }

    private companion object {
        const val CAMERA_REQUEST = 2717
    }
}
