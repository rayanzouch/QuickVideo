import Carbon
import Foundation

// Register only the chosen chord. No keyboard monitor or Accessibility permission.
final class HotKey {
    static let names = ["⌃⇧R", "⌃⌥R", "⌘⌥R", "⌃⇧D"]
    private static let chords = [
        (kVK_ANSI_R, controlKey | shiftKey), (kVK_ANSI_R, controlKey | optionKey),
        (kVK_ANSI_R, cmdKey | optionKey), (kVK_ANSI_D, controlKey | shiftKey)
    ]
    private var key: EventHotKeyRef?
    private var handler: EventHandlerRef?
    private(set) var current: Int?
    var pressed: (() -> Void)?

    init() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard),
                                 eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, opaque in
            guard let opaque = opaque, let event = event else { return OSStatus(eventNotHandledErr) }
            let owner = Unmanaged<HotKey>.fromOpaque(opaque).takeUnretainedValue()
            var id = EventHotKeyID()
            let status = GetEventParameter(event, EventParamName(kEventParamDirectObject),
                EventParamType(typeEventHotKeyID), nil, MemoryLayout<EventHotKeyID>.size, nil, &id)
            guard status == noErr, id.signature == 0x434C4950, Int(id.id) == owner.current
            else { return OSStatus(eventNotHandledErr) }
            owner.pressed?()
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), &handler)
    }
    func bind(_ index: Int) -> Bool {
        guard handler != nil, Self.chords.indices.contains(index) else { return false }
        if index == current { return true }
        let (code, mods) = Self.chords[index]
        var fresh: EventHotKeyRef?
        let id = EventHotKeyID(signature: 0x434C4950, id: UInt32(index))
        guard RegisterEventHotKey(UInt32(code), UInt32(mods), id, GetApplicationEventTarget(),
                                  0, &fresh) == noErr else { return false }
        if let key = key { UnregisterEventHotKey(key) }
        key = fresh
        current = index
        return true
    }
    deinit {
        if let key = key { UnregisterEventHotKey(key) }
        if let handler = handler { RemoveEventHandler(handler) }
    }
}
