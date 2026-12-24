using System.Text.Json;
using RotatingArtLauncher;

// Emit the real source-generated wire format with reflection disabled. Swift's
// decoder consumes this same fixture in the cross-language contract check.
var snapshot = new PocketSnapshot
{
    Games = [new PocketGame("game-1", "tModLoader · 日本語", "Local game", true, true, true)],
    SelectedID = "game-1",
    BundledPreviewID = "game-1",
    Busy = true, Launching = true, Message = "Launching tModLoader preview…",
    Settings = [new PocketSetting("HDR", "HDR lighting", "rendering", "Automatic", ["Automatic", "Off"])],
    JitAvailable = true, JitEnabled = false, Runtime = "JITless", Version = "0.1.27 / build 48",
    RuntimeModes = ["JITless", "JIT"], RuntimeNote = "Launch from StikDebug with tml-jit26.js.",
    Mods = [new PocketMod("Example.tmod", "Example", 1234)],
    DataLocation = "/Documents/Players & Worlds"
};
var json = JsonSerializer.Serialize(snapshot, PocketJsonContext.Default.PocketSnapshot);
using var document = JsonDocument.Parse(json);
if (document.RootElement.GetProperty("selectedID").GetString() != "game-1") throw new Exception("Selection acronym changed on the wire.");
if (document.RootElement.GetProperty("bundledPreviewID").GetString() != "game-1") throw new Exception("Bundled profile ID changed on the wire.");
if (document.RootElement.GetProperty("games")[0].GetProperty("title").GetString() != snapshot.Games[0].Title) throw new Exception("Unicode title changed.");
if (document.RootElement.GetProperty("settings")[0].GetProperty("options").GetArrayLength() != 2) throw new Exception("Settings missing.");
var destination = args.Length > 0 ? args[0] : throw new ArgumentException("Pass an output fixture path.");
File.WriteAllText(destination, json);
Console.WriteLine("PASS: reflection-free launcher snapshot, selection, Unicode and setting options.");
