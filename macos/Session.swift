import AVFoundation
import ScreenCaptureKit
import CoreGraphics

enum CaptureError: LocalizedError {
    case microphone, display, permission, missingFile, timeout
    var errorDescription: String? {
        switch self {
        case .microphone: return "Autorise le microphone dans Confidentialité et sécurité, ou désactive-le dans QuickVideo."
        case .display: return "L’écran principal est indisponible."
        case .permission: return "Autorise l’enregistrement de l’écran dans Confidentialité et sécurité puis relance QuickVideo."
        case .missingFile: return "Aucune vidéo exploitable. Vérifie le dossier de destination."
        case .timeout: return "Le moteur ne répond pas. Vérifie le fichier partiel dans le dossier des clips."
        }
    }
}

struct Options {
    let folder: URL
    let fps: Int
    let audio, mic: Bool
}

final class Session: NSObject, SCRecordingOutputDelegate, SCStreamDelegate {
    private var stream: SCStream?
    private var output: SCRecordingOutput?
    private var started = false, cancelled = false, finished = false
    private var guardTask: DispatchWorkItem?
    private let options: Options
    private let policy: Policy
    private let partial: URL
    private let final: URL
    var onReady: (() -> Void)?
    var onEnd: ((Result<URL?, Error>) -> Void)?

    init(_ options: Options, policy: Policy) {
        self.options = options
        self.policy = policy
        let date = DateFormatter()
        date.locale = Locale(identifier: "en_US_POSIX")
        date.dateFormat = "yyyy-MM-dd_HH-mm-ss"
        let name = "QuickVideo-" + date.string(from: Date()) + "-" + String(UUID().uuidString.prefix(6))
        self.final = options.folder.appendingPathComponent(String(name) + ".mp4")
        self.partial = options.folder.appendingPathComponent(String(name) + ".partial.mp4")
    }

    @MainActor func start() async {
        do {
            guard !cancelled else { return end(.success(nil)) }
            guard CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess()
            else { throw CaptureError.permission }
            if options.mic {
                let allowed = await AVCaptureDevice.requestAccess(for: .audio)
                guard allowed, AVCaptureDevice.default(for: .audio) != nil else { throw CaptureError.microphone }
            }
            guard !cancelled else { return end(.success(nil)) }
            watchdog(18)
            let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
            guard !cancelled, !finished else { return end(.success(nil)) }
            guard let display = content.displays.first(where: { $0.displayID == CGMainDisplayID() })
            else { throw CaptureError.display }
            try FileManager.default.createDirectory(at: options.folder, withIntermediateDirectories: true)
            let filter = SCContentFilter(display: display, excludingWindows: [])
            let config = SCStreamConfiguration()
            let mode = CGDisplayCopyDisplayMode(display.displayID)
            let size = policy.size(mode?.pixelWidth ?? display.width, mode?.pixelHeight ?? display.height)
            config.width = size.0
            config.height = size.1
            config.queueDepth = 3
            config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(options.fps))
            config.showsCursor = true
            config.capturesAudio = options.audio
            config.captureMicrophone = options.mic
            config.excludesCurrentProcessAudio = true
            let destination = SCRecordingOutputConfiguration()
            destination.outputURL = partial
            destination.videoCodecType = .h264
            destination.outputFileType = .mp4
            let writer = SCRecordingOutput(configuration: destination, delegate: self)
            let capture = SCStream(filter: filter, configuration: config, delegate: self)
            output = writer
            stream = capture
            try capture.addRecordingOutput(writer)
            try await capture.startCapture()
            started = true
            if finished { try? await capture.stopCapture() }
            else if cancelled { stop() }
        } catch { end(.failure(error)) }
    }

    func stop() {
        if finished { return }
        cancelled = true
        watchdog(12)
        guard started, let capture = stream else { return }
        started = false
        // The delegate, not the stop completion, owns file finalization.
        capture.stopCapture { [weak self] error in
            if let error = error {
                DispatchQueue.main.async { self?.end(.failure(error)) }
            }
        }
    }
    private func watchdog(_ seconds: Double) {
        guardTask?.cancel()
        let item = DispatchWorkItem { [weak self] in self?.end(.failure(CaptureError.timeout)) }
        guardTask = item
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds, execute: item)
    }
    private func end(_ result: Result<URL?, Error>) {
        guard !finished else { return }
        finished = true
        guardTask?.cancel()
        if started { stream?.stopCapture(completionHandler: nil) }
        stream = nil
        output = nil
        onEnd?(result)
    }
    func recordingOutputDidStartRecording(_ recordingOutput: SCRecordingOutput) {
        DispatchQueue.main.async { [weak self] in
            guard let self = self, !self.finished, !self.cancelled else { return }
            self.guardTask?.cancel()
            self.onReady?()
        }
    }
    func recordingOutputDidFinishRecording(_ recordingOutput: SCRecordingOutput) {
        DispatchQueue.main.async { [weak self] in
            guard let self = self, !self.finished else { return }
            do {
                let size = try self.partial.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                guard size > 256 else { throw CaptureError.missingFile }
                try FileManager.default.moveItem(at: self.partial, to: self.final)
                self.end(.success(self.final))
            } catch { self.end(.failure(error)) }
        }
    }
    func recordingOutput(_ recordingOutput: SCRecordingOutput, didFailWithError error: Error) {
        DispatchQueue.main.async { [weak self] in self?.end(.failure(error)) }
    }
    func stream(_ stream: SCStream, didStopWithError error: Error) {
        DispatchQueue.main.async { [weak self] in self?.end(.failure(error)) }
    }
}
