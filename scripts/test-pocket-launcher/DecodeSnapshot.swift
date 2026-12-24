import Foundation

@main struct DecodeSnapshot {
    static func main() throws {
        let data = try Data(contentsOf: URL(fileURLWithPath: CommandLine.arguments[1]))
        let state = try JSONDecoder().decode(LauncherSnapshot.self, from: data)
        precondition(state.selectedID == "game-1")
        precondition(state.bundledPreviewID == "game-1")
        precondition(state.busy && state.launching && state.message == "Launching tModLoader preview…")
        precondition(state.games.first?.title == "tModLoader · 日本語")
        precondition(state.settings.first?.options == ["Automatic", "Off"])
        precondition(state.jitAvailable && !state.jitEnabled && state.runtime == "JITless")
        precondition(state.runtimeModes == ["JITless", "JIT"] && state.runtimeNote == "Launch from StikDebug with tml-jit26.js.")
        precondition(state.mods.first?.id == "Example.tmod" && state.mods.first?.bytes == 1234)
        precondition(state.dataLocation == "/Documents/Players & Worlds")
        print("PASS: Swift decodes the actual managed launcher contract.")
    }
}
