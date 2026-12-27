import Foundation

@main struct Check {
    static func main() throws {
        let p = try Policy.read(URL(fileURLWithPath: "shared/policy.json"))
        precondition(p.defaults.fps == 30 && p.defaults.seconds == 0)
        precondition(!p.defaults.microphone && !p.defaults.systemAudio && !p.defaults.copyFile)
        precondition(p.size(3440,1440) == (1920,802))
        precondition(p.size(2560,1440) == (1920,1080))
        precondition(p.size(1280,720) == (1280,720))
        let events = ["toggle", "ready", "toggle", "toggle", "done"]
        let states = ["starting", "recording", "stopping", "stopping", "idle"]
        var current = "idle"
        for (event, expected) in zip(events,states) {
            current = p.next(current,event)
            precondition(current == expected)
        }
        precondition(p.next("starting","toggle") == "stopping")
        precondition(p.next("recording","failed") == "idle")
        print("Policy OK")
    }
}
