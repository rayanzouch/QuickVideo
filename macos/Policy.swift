import Foundation

struct Policy: Decodable {
    let maxWidth, maxHeight, maxSeconds: Int
    let frameRates: [Int]
    let defaults: Defaults
    let transitions: [String: [String: String]]
    struct Defaults: Decodable {
        let fps, seconds: Int
        let microphone, systemAudio, copyFile: Bool
    }

    static func read(_ url: URL) throws -> Policy {
        try JSONDecoder().decode(Policy.self, from: Data(contentsOf: url))
    }

    func next(_ state: String, _ signal: String) -> String {
        transitions[state]?[signal] ?? state
    }

    func size(_ width: Int, _ height: Int) -> (Int, Int) {
        let factor = min(1.0, Double(maxWidth) / Double(width), Double(maxHeight) / Double(height))
        return (max(2, Int(Double(width) * factor) / 2 * 2),
                max(2, Int(Double(height) * factor) / 2 * 2))
    }
}
