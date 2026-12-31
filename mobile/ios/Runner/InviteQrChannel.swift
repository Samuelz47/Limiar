import AVFoundation
import Flutter
import UIKit

final class InviteQrChannel {
  private let channel: FlutterMethodChannel
  private var scanning = false

  init(messenger: FlutterBinaryMessenger, presenter: @escaping () -> UIViewController?) {
    channel = FlutterMethodChannel(name: "limiar/invite_qr", binaryMessenger: messenger)
    channel.setMethodCallHandler { [weak self] call, result in
      guard call.method == "scan", let self else {
        return result(FlutterMethodNotImplemented)
      }
      guard !self.scanning else { return result(nil) }
      self.scanning = true
      self.requestCamera { allowed in
        guard allowed else {
          self.scanning = false
          return result(FlutterError(code: "permissionDenied", message: nil, details: nil))
        }
        guard
          UIApplication.shared.applicationState != .background,
          let root = presenter(), root.presentedViewController == nil
        else {
          self.scanning = false
          return result(nil)
        }
        let reader = InviteQrViewController(
          validate: { candidate, reply in
            self.channel.invokeMethod("candidate", arguments: candidate) {
              reply($0 as? Bool == true)
            }
          },
          complete: { response in
            self.scanning = false
            result(response)
          })
        reader.modalPresentationStyle = .fullScreen
        root.present(reader, animated: true)
      }
    }
  }

  private func requestCamera(_ callback: @escaping (Bool) -> Void) {
    switch AVCaptureDevice.authorizationStatus(for: .video) {
    case .authorized:
      callback(true)
    case .notDetermined:
      AVCaptureDevice.requestAccess(for: .video) { allowed in
        DispatchQueue.main.async { callback(allowed) }
      }
    default:
      callback(false)
    }
  }
}

/// AVFoundation entrega só o texto do QR. O preview vive apenas na tela.
private final class InviteQrViewController: UIViewController, AVCaptureMetadataOutputObjectsDelegate {
  private let capture = AVCaptureSession()
  private let cameraQueue = DispatchQueue(label: "limiar.invite-qr.camera")
  private lazy var preview = AVCaptureVideoPreviewLayer(session: capture)
  private let validate: (String, @escaping (Bool) -> Void) -> Void
  private var complete: FlutterResult?
  private var checking = false
  private var closed = false
  private var response: Any?

  init(validate: @escaping (String, @escaping (Bool) -> Void) -> Void,
       complete: @escaping FlutterResult) {
    self.validate = validate
    self.complete = complete
    super.init(nibName: nil, bundle: nil)
  }

  @available(*, unavailable)
  required init?(coder: NSCoder) { fatalError() }

  override func viewDidLoad() {
    super.viewDidLoad()
    view.backgroundColor = .black
    preview.videoGravity = .resizeAspectFill
    view.layer.addSublayer(preview)

    let instruction = UILabel()
    instruction.text = "Aponte para um QR de convite do Limiar."
    instruction.textAlignment = .center
    instruction.numberOfLines = 0
    instruction.font = .preferredFont(forTextStyle: .body)
    instruction.adjustsFontForContentSizeCategory = true
    instruction.textColor = .white
    instruction.backgroundColor = .black
    instruction.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(instruction)

    let cancel = UIButton(type: .system)
    cancel.setTitle("Cancelar", for: .normal)
    cancel.tintColor = .white
    cancel.backgroundColor = .black
    cancel.addTarget(self, action: #selector(cancelled), for: .touchUpInside)
    cancel.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(cancel)

    let safe = view.safeAreaLayoutGuide
    NSLayoutConstraint.activate([
      instruction.topAnchor.constraint(equalTo: safe.topAnchor),
      instruction.leadingAnchor.constraint(equalTo: safe.leadingAnchor, constant: 16),
      instruction.trailingAnchor.constraint(equalTo: safe.trailingAnchor, constant: -16),
      instruction.heightAnchor.constraint(greaterThanOrEqualToConstant: 44),
      cancel.bottomAnchor.constraint(equalTo: safe.bottomAnchor),
      cancel.centerXAnchor.constraint(equalTo: safe.centerXAnchor),
      cancel.heightAnchor.constraint(greaterThanOrEqualToConstant: 44),
      cancel.widthAnchor.constraint(greaterThanOrEqualToConstant: 120),
    ])
    NotificationCenter.default.addObserver(
      self, selector: #selector(appDidEnterBackground),
      name: UIApplication.didEnterBackgroundNotification,
      object: nil)
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    preview.frame = view.bounds
  }

  override func viewDidAppear(_ animated: Bool) {
    super.viewDidAppear(animated)
    // Fechado ainda durante a abertura (ex.: foi para segundo plano): a câmera nem liga.
    guard !closed else { return dismiss(animated: false) }
    cameraQueue.async { [weak self] in self?.startCamera() }
  }

  override func viewWillDisappear(_ animated: Bool) {
    super.viewWillDisappear(animated)
    cameraQueue.async { [capture] in capture.stopRunning() }
  }

  /// Ponto único da resposta: vale também se a tela sair sem passar por `finish`, para o
  /// "Ler QR" nunca ficar preso esperando.
  override func viewDidDisappear(_ animated: Bool) {
    super.viewDidDisappear(animated)
    closed = true
    complete?(response)
    complete = nil
  }

  private func startCamera() {
    let output = AVCaptureMetadataOutput()
    guard
      let camera = AVCaptureDevice.default(for: .video),
      let input = try? AVCaptureDeviceInput(device: camera),
      capture.canAddInput(input)
    else { return cameraUnavailable() }
    capture.addInput(input)
    guard capture.canAddOutput(output) else { return cameraUnavailable() }
    capture.addOutput(output)
    guard output.availableMetadataObjectTypes.contains(.qr) else { return cameraUnavailable() }
    output.setMetadataObjectsDelegate(self, queue: .main)
    output.metadataObjectTypes = [.qr]
    if let connection = preview.connection {
      if #available(iOS 17.0, *) {
        if connection.isVideoRotationAngleSupported(90) { connection.videoRotationAngle = 90 }
      } else if connection.isVideoOrientationSupported {
        connection.videoOrientation = .portrait
      }
    }
    capture.startRunning()
    if !capture.isRunning { cameraUnavailable() }
  }

  private func cameraUnavailable() {
    DispatchQueue.main.async {
      self.finish(FlutterError(code: "cameraUnavailable", message: nil, details: nil))
    }
  }

  func metadataOutput(
    _ output: AVCaptureMetadataOutput, didOutput metadataObjects: [AVMetadataObject],
    from connection: AVCaptureConnection
  ) {
    guard
      !closed, !checking,
      let candidate = (metadataObjects.first as? AVMetadataMachineReadableCodeObject)?.stringValue
    else { return }
    checking = true
    validate(candidate) { [weak self] accepted in
      guard let self, !self.closed else { return }
      self.checking = false
      if accepted { self.finish(candidate) }
    }
  }

  @objc private func cancelled() { finish(nil) }

  @objc private func appDidEnterBackground(_ notification: Notification) { finish(nil) }

  private func finish(_ response: Any?) {
    guard !closed else { return }
    closed = true
    self.response = response
    dismiss(animated: true)
  }
}
