import SwiftUI

private extension Color {
    init(hex: UInt32) {
        self.init(red: Double((hex >> 16) & 255) / 255, green: Double((hex >> 8) & 255) / 255, blue: Double(hex & 255) / 255)
    }
}

// Values mirror reference/pocket-launcher/ui/launcher/src/styles/tml-theme.css.
private struct PocketPalette {
    let light: Bool
    var style: String = "tml"
    var bg: Color { Color(hex: style == "tml" ? (light ? 0xe4ecf8 : 0x131b37) : style == "liquid" ? (light ? 0xdfefeb : 0x101f26) : (light ? 0xf5f6f3 : 0x0c0f14)) }
    var surface: Color { Color(hex: style == "tml" ? (light ? 0xf6f9ff : 0x212b4f) : style == "liquid" ? (light ? 0xedf7f5 : 0x20373e) : (light ? 0xffffff : 0x20262f)) }
    var nav: Color { Color(hex: style == "tml" ? (light ? 0xeef4fd : 0x171f3e) : style == "liquid" ? (light ? 0xedf7f5 : 0x20373e) : (light ? 0xfafbf8 : 0x12161c)) }
    var text: Color { Color(hex: style == "tml" ? (light ? 0x1d2a47 : 0xe9edff) : style == "liquid" ? (light ? 0x223d40 : 0xe0eeee) : (light ? 0x24362e : 0xdce2ed)) }
    var muted: Color { Color(hex: style == "tml" ? (light ? 0x53648a : 0xbec9ee) : style == "liquid" ? (light ? 0x405f63 : 0xb1cac8) : (light ? 0x68766d : 0x9ba6b7)) }
    var line: Color { Color(hex: style == "tml" ? (light ? 0xb7c5df : 0x465889) : style == "liquid" ? (light ? 0x40696a : 0xb2d7d4) : (light ? 0xe1e6df : 0xffffff)).opacity(style == "liquid" ? (light ? 0.28:0.27):style == "default" && !light ? 19.0/255:1) }
    var edge: Color { Color(hex: style == "tml" ? (light ? 0x8b9bb6 : 0x090e21) : style == "liquid" ? (light ? 0x588b82 : 0xcafaf2) : (light ? 0xffffff : 0x364337)).opacity(style == "liquid" ? (light ? 0.34:0.24):1) }
    var control: Color { Color(hex: style == "tml" ? (light ? 0xe3ebf9 : 0x354881) : style == "liquid" ? (light ? 0xc1e5de : 0x30574f) : (light ? 0xe4eaf6 : 0x243b62)) }
    var accent: Color { Color(hex: style == "tml" ? (light ? 0x4369a6 : 0xa9c6ff) : style == "liquid" ? (light ? 0x226f66 : 0x9de8d5) : (light ? 0x365c9b : 0xaecbff)) }
    var launch: Color { Color(hex: style == "tml" ? (light ? 0xa8c4ed : 0x495eab) : style == "liquid" ? (light ? 0xa9dece : 0x365f56) : (light ? 0xb4d1ff : 0x242b36)) }
}

private enum Destination: String, CaseIterable {
    case home = "Home", games = "Games", mods = "Mods", controls = "Controls", settings = "Settings" // Launcher translation keys
    var icon: String {
        switch self {
        case .home: return "line.3.horizontal"
        case .games: return "gamecontroller"
        case .mods: return "rectangle.split.1x2"
        case .controls: return "slider.horizontal.3"
        case .settings: return "gearshape"
        }
    }
}

struct PocketLauncherView: View {
    @Environment(\.launcherText) private var launcherText
    @ObservedObject var model: LauncherModel
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @AppStorage("PocketLauncher.theme") private var theme = "System"
    @AppStorage("PocketLauncher.interface") private var interfaceStyle = "tml"
    @AppStorage("PocketLauncher.background") private var backgroundStyle = "none"
    @AppStorage("PocketLauncher.backgroundTint") private var backgroundTint = "#a8bea6"
    @AppStorage("PocketLauncher.motion") private var motion = true
    @State private var page: Destination = .home
    @State private var homeTab = "Dashboard"
    @State private var gameTab = "Terraria"
    @State private var modTab = "Installed"
    @State private var settingTab = "Appearance"
    @State private var query = ""
    @State private var sheet: String?
    @State private var binding: LauncherSetting?
    @State private var bindingText = ""

    private var palette: PocketPalette { PocketPalette(light: theme == "Light" || (theme == "System" && scheme == .light), style: interfaceStyle) }
    private var workshopState: PocketWorkshopState { (try? JSONDecoder().decode(PocketWorkshopState.self, from: Data(model.state.workshop.utf8))) ?? PocketWorkshopState() }
    private var selected: LauncherGame? { model.selected }
    private var hasTerraria: Bool { model.state.games.contains(where: { !$0.prepared && $0.terraria }) }
    private var readyCount: Int {
        (hasTerraria ? 1 : 0) +
        (model.state.games.contains(where: { $0.prepared }) ? 1 : 0) + 1
    }
    // Labels also used as stable selection identifiers.
    private var settingsTabs: [String] { ["Appearance", "Game & runtime", "Rendering", "Touch & input", "Patches", "Storage & downloads", "About"] } // Launcher translation keys

    var body: some View {
        GeometryReader { size in
            let portrait = size.size.width <= 480
            ZStack {
                background
                VStack(spacing: 0) {
                    HStack(spacing: 0) {
                        if !portrait { navigationBar(portrait:false,compact:size.size.height < 550).frame(width:size.size.height < 550 && size.size.width >= 600 ? 82 : size.size.width <= 760 ? 80:100) }
                        VStack(spacing: 0) {
                            header(inlineTabs:size.size.width >= 620)
                            if size.size.width < 620 { tabs }
                            ScrollView {
                                pageContent(wide: size.size.width > 640)
                                    .padding(.horizontal, portrait ? 12 : 20)
                                    .padding(.vertical, 10)
                                    .frame(maxWidth: 1280)
                                    .frame(maxWidth: .infinity, alignment: .topLeading)
                            }
                            .id(page)
                            if page == .home { launchDock(portrait: portrait) }
                        }
                    }
                    if portrait { navigationBar(portrait: true, bottomClearance: model.invertedPortrait ? max(0, size.safeAreaInsets.top - size.safeAreaInsets.bottom) : 0) }
                }
                .padding(.top, model.invertedPortrait ? min(0, size.safeAreaInsets.bottom - size.safeAreaInsets.top) : 0)
                // Anchor portrait navigation to the physical edge. Only an
                // upside-down cutout reserves space beneath the buttons.
                .ignoresSafeArea(.container, edges: portrait && model.interfaceOrientation != .portraitUpsideDown ? .bottom : [])
                // iOS reserves both horizontal safe-area margins. The source
                // rail needs only the physical cutout side reserved.
                .padding(.leading, !portrait && model.interfaceOrientation == .landscapeLeft ? -size.safeAreaInsets.leading : 0)
                .padding(.trailing, !portrait && model.interfaceOrientation == .landscapeRight ? -size.safeAreaInsets.trailing : 0)
                if model.state.launching {
                    CampfireSplash(profile: selected?.title ?? "tModLoader preview", message: model.state.message, motion: motion)
                        .transition(.opacity)
                } else if model.state.busy {
                    palette.bg.opacity(0.75).ignoresSafeArea()
                    VStack(spacing: 14) {
                        ProgressView().tint(palette.accent)
                        Text(model.state.message.isEmpty ? launcherText("Please wait…") : model.state.message)
                            .font(.callout)
                    }.padding(28).background(palette.surface, in: RoundedRectangle(cornerRadius: 6))
                        .accessibilityAddTraits(.updatesFrequently)
                }
            }
            .foregroundStyle(palette.text)
            .font(.system(size: 13))
            .tint(palette.accent)
            .animation(motion && !reduceMotion ? .easeInOut(duration: 0.2) : nil, value: page)
            .animation(motion && !reduceMotion ? .easeInOut(duration: 0.2) : nil, value: model.state.launching)
        }
        .preferredColorScheme(model.state.launching ? .dark : theme == "System" ? nil : theme == "Light" ? .light : .dark)
        .sheet(isPresented: Binding(get: { sheet != nil }, set: { if !$0 { sheet = nil } })) { sheetContent }
        .alert("Edit \(binding?.title ?? "binding")", isPresented: Binding(get: { binding != nil }, set: { if !$0 { binding = nil } })) {
            TextField(launcherText("Key name or mouse button"), text: $bindingText)
                .textInputAutocapitalization(.never).autocorrectionDisabled()
            Button(launcherText("Cancel"), role: .cancel) { binding = nil }
            Button(launcherText("Save")) {
                if let setting = binding { model.send("setting", id: setting.id, value: bindingText) }
                binding = nil
            }
        } message: {
            Text(binding?.id == "RenderScale" ? "Enter 0.5–3.0 pixels per point." : "Use an SDL key name such as Space or Mouse Left. Clear to unassign.")
        }
        .alert(launcherText("Launcher"), isPresented: Binding(get: { model.error != nil }, set: { if !$0 { model.error = nil } })) {
            Button(launcherText("OK")) { model.error = nil }
        } message: { Text(model.error ?? "") }
    }

    private var background: some View {
        ZStack {
            if interfaceStyle == "tml" {PocketSourceGradient(gradient:Gradient(stops:[.init(color:Color(hex:palette.light ? 0xf3f7fe:0x151c38),location:0),.init(color:palette.bg,location:0.45),.init(color:Color(hex:palette.light ? 0xd8e4f7:0x202a4e),location:1)]),degrees:155)} else {palette.bg}
            if interfaceStyle == "tml" && backgroundStyle == "none" {
            Canvas { context, size in
                let stars: [(CGFloat, CGFloat, CGFloat)] = [(17,31,2),(85,104,2),(163,49,2),(132,12,1),(42,79,1),(170,115,1)]
                for x in stride(from: CGFloat(0), to: size.width, by: 188) {
                    for y in stride(from: CGFloat(0), to: size.height, by: 132) {
                        for (dx,dy,w) in stars {
                            context.fill(Path(CGRect(x: x+dx, y: y+dy, width: w, height: w)), with: .color(Color(hex:palette.light ? 0x7d90b8:0xb1beef).opacity(palette.light ? 0.22:0.26)))
                        }
                    }
                }
            }.accessibilityHidden(true)
            }
            PocketMediaBackground(mode:backgroundStyle,tint:.pocketHex(backgroundTint),playing:motion && !reduceMotion && !model.state.launching,light:palette.light)
        }.ignoresSafeArea()
    }

    private func navigationBar(portrait:Bool,compact:Bool=false,bottomClearance:CGFloat=0) -> some View {
        Group {
            if portrait {
                HStack(spacing: 3) { ForEach(Destination.allCases, id: \.self) { destination in navigationItem(destination) } }
                    .padding(.horizontal, 8).padding(.vertical, 6)
                    .padding(.bottom, bottomClearance)
            } else {
                VStack(spacing: 8) {
                    if !compact {asset("pocket-launcher.png").frame(width:42,height:42).padding(.bottom,25).padding(.top,18)}
                    ForEach(Destination.allCases,id:\.self) { destination in
                        if compact {Spacer(minLength:0)}
                        navigationItem(destination,compact:compact)
                    }
                    Spacer(minLength:8)
                }.padding(.horizontal, 8)
            }
        }.background {
            // Extend the same navigation material through the cutout strip;
            // only the buttons participate in safe-area layout.
            Group {
                if interfaceStyle == "liquid" {palette.surface.opacity(0.6).background(.ultraThinMaterial)}
                else {palette.nav}
            }.ignoresSafeArea(.container, edges: portrait ? .bottom : [.leading, .top, .bottom])
        }
            .overlay(alignment:portrait ? .top:.trailing) {if interfaceStyle == "tml" {Rectangle().fill(palette.line.opacity(0.45)).frame(width:portrait ? nil:1,height:portrait ? 1:nil)}}
    }

    private func navigationItem(_ destination:Destination,compact:Bool=false) -> some View {
        Button {
            page = destination
            query = ""
        } label: {
            VStack(spacing: 5) {
                asset("nav-\(destination.rawValue.lowercased()).png").renderingMode(.template).frame(width: 21, height: 21)
                Text(launcherText(destination.rawValue)).font(.system(size:compact ? 10:11,weight:.medium)).lineLimit(1)
            }
            .frame(maxWidth:.infinity).frame(minHeight:compact ? 52:56)
            .background {
                if page == destination {
                    RoundedRectangle(cornerRadius:interfaceStyle == "tml" ? 6:28).fill(interfaceStyle == "tml" ? palette.control:Color(hex:palette.light ? 0xe5e7e7:0x272727))
                        .overlay {if interfaceStyle == "tml" {RoundedRectangle(cornerRadius:6).stroke(palette.accent,lineWidth:1)}}
                        .allowsHitTesting(false)
                }
            }
            .foregroundStyle(page == destination ? (interfaceStyle == "tml" ? palette.accent:palette.text):palette.muted)
            .contentShape(Rectangle())
        }.buttonStyle(.plain)
            .accessibilityIdentifier("nav.\(destination.rawValue.lowercased())")
            .accessibilityAddTraits(page == destination ? [.isSelected] : [])
    }

    private func header(inlineTabs: Bool) -> some View {
        HStack(spacing: 12) {
            if page == .home {asset("wordmark.png").scaledToFit().frame(width:inlineTabs ? 100:82,height:28).accessibilityLabel(launcherText("TMLPocket"))}
            else {Text(page == .controls ? launcherText("Control management") : launcherText(page.rawValue)).font(.system(size:18,weight:.semibold))}
            if inlineTabs && page != .controls {tabContent(inline:true)} else {Spacer(minLength:0)}
            if page == .mods {
                Button {model.send("importMods")} label:{Image(systemName:"square.and.arrow.down").font(.system(size:19)).frame(width:44,height:44)}
                    .accessibilityLabel(launcherText("Import mods")).disabled(model.state.busy)
                    .accessibilityIdentifier("mods.import")
            }
            Button { sheet = "Help" } label: { Image(systemName: "info.circle").font(.system(size: 19)) }
                .frame(width: 44, height: 44).accessibilityLabel(launcherText("Page help"))
            Button { sheet = "Downloads" } label: {
                VStack(spacing: 3) {
                    Image(systemName: "arrow.down.to.line").font(.system(size: 19))
                    if workshopState.downloading == true { Text(launcherText("Active")).font(.system(size: 7)) }
                }.frame(width:44,height:44)
            }.accessibilityLabel(launcherText("Downloads")).accessibilityIdentifier("launcher.downloads")
        }.padding(.horizontal, 20).frame(minHeight: 48)
            .overlay(alignment: .bottom) { palette.edge.frame(height: 1) }
    }

    private var tabs:some View {tabContent(inline:false)}
    @ViewBuilder private func tabContent(inline:Bool)->some View {
        switch page {
        case .home: tabStrip(["Dashboard", "Profile overview"], selection:$homeTab,inset:inline ? 6:20) // Launcher translation keys
        case .games: tabStrip(["Terraria", "tModLoader"], selection:$gameTab,inset:inline ? 6:20)
        case .mods: tabStrip(["Installed", "Download", "Resources", "Mod packs"], selection:$modTab,inset:inline ? 6:20) // Launcher translation keys
        case .settings: tabStrip(settingsTabs,selection:$settingTab,inset:inline ? 6:20)
        case .controls: EmptyView()
        }
    }

    private func tabStrip(_ items: [String], selection: Binding<String>, trailing:String?=nil,inset:CGFloat=20)->some View {
        HStack(spacing: 0) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 20) {
                    ForEach(items, id: \.self) { item in
                        Button { selection.wrappedValue = item } label: {
                            Text(launcherText(item)).font(.system(size: 13, weight: selection.wrappedValue == item ? .semibold : .regular))
                                .foregroundStyle(selection.wrappedValue == item ? palette.accent : palette.muted)
                                .padding(.vertical, 14)
                                .overlay(alignment: .bottom) {
                                    if selection.wrappedValue == item { palette.accent.frame(height: 2) }
                                }
                        }.buttonStyle(.plain).accessibilityAddTraits(selection.wrappedValue == item ? [.isSelected] : [])
                    }
                }.padding(.horizontal,inset)
            }
            if let trailing {
                Text(launcherText(trailing) + "\n" + launcherText("[not implemented]")).font(.system(size: 9)).foregroundStyle(palette.muted)
                    .padding(.trailing, 12).fixedSize(horizontal: true, vertical: false)
            }
        }.overlay(alignment: .bottom) { palette.line.opacity(0.5).frame(height: 1) }
    }

    // Bound SwiftUI's runtime generic metadata on devices with a 1 MB main
    // stack. Opaque `some View` helpers alone still expand their full types.
    private func pageContent(wide: Bool) -> AnyView {
        switch page {
        case .home:
            if homeTab == "Profile overview" { return AnyView(overview) }
            return dashboard(wide: wide)
        case .games: return AnyView(gamesPage(wide: wide))
        case .mods: return AnyView(modsPage)
        case .controls: return AnyView(controlsPage)
        case .settings: return AnyView(settingsPage)
        }
    }

    private func dashboard(wide: Bool) -> AnyView {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 12, alignment: .top), count: wide ? 2 : 1)
        return AnyView(LazyVGrid(columns: columns, alignment: .leading, spacing: 16) {
            dashboardSetup(wide: wide)
            dashboardShortcuts
        })
    }

    private func dashboardSetup(wide: Bool) -> AnyView {
        AnyView(
            panel {
                VStack(spacing: 0) {
                    dashboardCover(wide: wide)
                    setupRow(launcherText("Terraria"), detail: hasTerraria ? "Installed game folder" : "Download from Steam or import your game", image: "terraria.png", ready: hasTerraria) { page = .games; gameTab = "Terraria" }
                    setupRow(launcherText("tModLoader"), detail: model.state.games.first(where: { $0.prepared })?.title ?? "Import a prepared game folder", image: "tmodloader.png", ready: model.state.games.contains(where: { $0.prepared })) { page = .games; gameTab = "tModLoader" }
                    setupRow(launcherText("Runtime"), detail: model.state.jitAvailable ? "\(model.state.runtime) · JIT \(model.state.jitEnabled ? "enabled" : "disabled")" : model.state.runtime, symbol: "cpu", ready: true) { page = .settings; settingTab = "Game & runtime" }
                }
            }
        )
    }

    private func dashboardCover(wide: Bool) -> AnyView {
        AnyView(
                    ZStack(alignment: .bottomLeading) {
                        GeometryReader { cover in
                            asset("forest.webp").scaledToFill()
                                .frame(width: cover.size.width, height: cover.size.height).clipped()
                        }.frame(height: wide ? 180 : 140)
                        LinearGradient(colors: [.clear, .black.opacity(0.85)], startPoint: .top, endPoint: .bottom)
                        HStack(alignment: .bottom) {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(launcherText("Game setup")).font(.system(size: 12))
                                Text("tModLoader").font(.system(size: 34, weight: .semibold)).tracking(-1.2)
                            }
                            Spacer()
                            Text(launcherText("{value} / 3 ready", value: String(readyCount)))
                                .font(.system(size: 11)).padding(6).background(.black.opacity(0.6), in: RoundedRectangle(cornerRadius: 4))
                        }.foregroundStyle(.white).padding(16)
                    }.frame(height: wide ? 180 : 140)
        )
    }

    private var dashboardShortcuts: AnyView {
        AnyView(
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text(launcherText("Shortcuts")).font(.system(size: 14, weight: .semibold))
                    Spacer()
                    Text(launcherText("Customize [not implemented]")).font(.system(size: 10)).foregroundStyle(palette.muted)
                }.frame(minHeight: 28)
                LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 8) {
                    tool(launcherText("Mod management"), detail: launcherText("Import local mod files"), icon: "puzzlepiece.extension") { page = .mods; modTab = "Installed" }
                    tool(launcherText("Get mods"), detail: launcherText("Browse Steam Workshop"), icon: "arrow.down.to.line") { page = .mods; modTab = "Download" }
                    tool(launcherText("Control management"), detail: launcherText("Bindings & input"), icon: "slider.horizontal.3") { page = .controls }
                    tool(launcherText("Game directory"), detail: launcherText("Resources & saves"), icon: "folder") { page = .settings; settingTab = "Storage & downloads" }
                }
            }
        )
    }

    private var overview: some View {
        panel {
            VStack(alignment: .leading, spacing: 18) {
                HStack {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(launcherText("Configuration overview")).font(.headline)
                        Text(selected?.title ?? launcherText("No game version installed")).foregroundStyle(palette.muted)
                    }
                    Spacer()
                    Button(launcherText("Manage ›")) { page = .games }
                }
                HStack(spacing: 24) {
                    VStack(alignment: .leading, spacing: 8) { Text("\(model.state.mods.count)"); Text(launcherText("Installed mod files")).foregroundStyle(palette.muted) }
                    Button { page = .controls } label: { VStack(spacing: 8) { Image(systemName: "slider.horizontal.3"); Text(launcherText("Control management")) } }
                    Button { sheet = "Downloads" } label: { VStack(alignment: .leading, spacing: 8) { Text("\((workshopState.downloading == true ? 1 : 0) + (PocketStoreState.read(model).working == true ? 1 : 0)) active"); Text(launcherText("Download tasks")).foregroundStyle(palette.muted) } }
                }.font(.system(size: 12))
            }.padding(20)
        }
    }

    private func gamesPage(wide: Bool) -> some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack {
                Text(gameTab == "Terraria" ? "Terraria game management" : "tModLoader versions").font(.headline)
                Spacer()
                Button { model.send("refresh") } label: { Image(systemName: "arrow.clockwise") }.frame(width: 44, height: 44).accessibilityLabel(launcherText("Refresh library"))
                action(launcherText("Import ZIP / folder"), icon: "plus", type: "importFolder").disabled(PocketStoreState.read(model).working == true)
            }
            PocketStorePanel(model:model,kind:gameTab=="Terraria" ? "terraria":"tml").id(gameTab)
            HStack {
                Text(launcherText("Imported games")).font(.headline)
                Spacer()
                Text(launcherText("{value} installed", value: String(model.state.games.count))).foregroundStyle(palette.muted)
            }
            if model.state.games.isEmpty {
                empty(launcherText("No imported games"), icon: "gamecontroller", detail: launcherText("Import a ZIP or folder containing the executable and its content."))
            } else {
                panel {
                    VStack(spacing: 0) {
                        ForEach(model.state.games) { game in
                            HStack(spacing: 12) {
                                asset(game.prepared ? "tmodloader.png" : "terraria.png").frame(width: 42, height: 42)
                                VStack(alignment: .leading, spacing: 4) {
                                    Text(game.title).font(.system(size: 14, weight: .semibold))
                                    Text(game.folder).font(.system(size: 11)).foregroundStyle(palette.muted)
                                }
                                Spacer(minLength: 8)
                                Button { model.send("select", id: game.id) } label: {
                                    Label(game.id == model.state.selectedID ? "Selected" : "Use", systemImage: game.id == model.state.selectedID ? "checkmark.circle.fill" : "circle")
                                }.accessibilityIdentifier("game.select.\(game.id)")
                            }.padding(16)
                            Divider().overlay(palette.line)
                        }
                    }
                }
            }
        }
    }

    private var modsPage: some View {
        VStack(alignment: .leading, spacing: 16) {
            if modTab == "Installed" {
                HStack { Text(launcherText("Mods")).font(.headline); Spacer(); Text("tModLoader").font(.caption).foregroundStyle(palette.muted) }
                panel {
                    HStack { Image(systemName: "magnifyingglass"); TextField(launcherText("Search installed mods"), text: $query).autocorrectionDisabled() }.padding(16)
                }
                Text(launcherText("Changes save immediately for the next mod load. Required mods enable together; disabling a requirement also disables its dependent mods.")).font(.caption).foregroundStyle(palette.muted)
                if !model.state.modsError.isEmpty { Text(model.state.modsError).foregroundStyle(.red).textSelection(.enabled) }
                if model.state.mods.isEmpty {
                    empty(launcherText("No local mod files"), icon: "puzzlepiece.extension", detail: launcherText("Import .tmod files or copy them into the selected game's Mods folder. Use the switches below to enable installed mods."))
                } else {
                    panel {
                        VStack(spacing: 0) {
                            ForEach(model.state.mods.filter { query.isEmpty || $0.name.localizedCaseInsensitiveContains(query) || $0.internalName.localizedCaseInsensitiveContains(query) || $0.id.localizedCaseInsensitiveContains(query) }) { mod in
                                HStack {
                                    Image(systemName: "puzzlepiece.extension").foregroundStyle(palette.accent)
                                    VStack(alignment: .leading, spacing: 4) {
                                        Text(mod.name).fontWeight(.medium)
                                        Text(mod.internalName + (mod.version.isEmpty ? "" : " · v" + mod.version)).font(.caption).foregroundStyle(palette.muted)
                                    }
                                    Spacer()
                                    if mod.locked { Text(launcherText("Launcher patch")).font(.caption).foregroundStyle(palette.muted) }
                                    Toggle(launcherText("Enabled"),isOn:Binding(get:{mod.enabled},set:{model.send("setModEnabled",id:mod.id,value:$0 ? "on":"off")}))
                                        .labelsHidden().disabled(model.state.busy || mod.locked || mod.error != nil || !model.state.modsError.isEmpty)
                                        .accessibilityLabel(launcherText("Enable ") + mod.name).accessibilityIdentifier("mods.enabled.\(mod.id)")
                                    Text(ByteCountFormatter.string(fromByteCount: mod.bytes, countStyle: .file)).font(.caption).foregroundStyle(palette.muted)
                                }.padding(16)
                                if let error=mod.error { Text(error).font(.caption).foregroundStyle(.red).padding(.horizontal,16).padding(.bottom,8) }
                                if !mod.dependencies.isEmpty { Text(launcherText("Requires: ") + mod.dependencies.joined(separator:", ")).font(.caption).foregroundStyle(palette.muted).padding(.horizontal,16).padding(.bottom,8) }
                                Divider().overlay(palette.line)
                            }
                        }
                    }
                }
                action(launcherText("Import mod files"), icon: "square.and.arrow.down", type:"importMods",enabled:!model.state.busy)
                if selected?.prepared != true { Text(launcherText("Select a prepared tModLoader game first.")).foregroundStyle(palette.muted) }
                action(launcherText("Open game to manage mods"), icon: "play.fill", type: "launch", enabled: selected?.prepared == true)
                panel {
                    VStack(spacing: 0) {
                        supported(launcherText("Enable & disable mods"), detail: launcherText("Use the switches above. Configuration options remain in the game's Mods menu."))
                        supported(launcherText("Remove mod files"), detail: launcherText("Use Files in the game's Mods folder"))
                        supported(launcherText("Required dependencies"), detail: launcherText("Installed requirements enable together. Missing or outdated requirements show an error."))
                    }
                }
            } else if modTab == "Download" {
                PocketWorkshopView(model: model)
            } else if modTab == "Resources" {
                gameSelector
                PocketWorkshopView(model: model, resources: true)
            } else {
                panel { supported(launcherText("Mod packs"), detail: launcherText("Available in the existing game's Mods → Mod Packs menu.")) }
                action(launcherText("Open game for mod packs"), icon: "play.fill", type: "launch", enabled: selected?.prepared == true)
                panel { unavailable(launcherText("Launcher pack manager"), detail: launcherText("Importing and applying packs without opening the game")) }
            }
        }
    }

    private var controlsPage: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack { Text(launcherText("Control layouts")).font(.headline); Spacer(); Text(launcherText("Import / export [not implemented]")).font(.caption).foregroundStyle(palette.muted) }
            gameSelector
            panel {
                VStack(alignment: .leading, spacing: 12) {
                    Label(launcherText("Current game controls"), systemImage: "gamecontroller").font(.headline)
                    Text(selected?.title ?? launcherText("Select an imported game to edit its bindings.")).foregroundStyle(palette.muted)
                    Text(launcherText("Choose Original controls or Pocket controls below. Each keeps its own layout. Drag controls to move; tap Pocket controls for appearance, size and key mapping. Hold empty space to add a button.")).font(.caption).foregroundStyle(palette.muted)
                    action(launcherText("Edit control layout"), icon: "slider.horizontal.3", type: "editControls", enabled: selected != nil)
                }.padding(16)
            }
            if selected?.legacy == true { runtimeControls }
            settingsGroup("input")
            settingsGroup("touch")
            settingsGroup("controller")
            panel { VStack(spacing: 0) {
                unavailable(launcherText("Control-pack library"), detail: launcherText("Save, apply, copy and delete layouts"))
                supported(launcherText("Control artwork"), detail: launcherText("Existing native sticks, buttons and editable hotkeys"))
                unavailable(launcherText("Live item / target artwork"), detail: launcherText("Held-item sprites, interaction targets and smart-cursor state readback"))
                unavailable(launcherText("Pocket radial menus & game-patch actions"), detail: launcherText("Radial menus, target lock, custom polygons and game HUD editing"))
                unavailable(launcherText("PE control texture packs"), detail: launcherText("Additional artwork packs"))
            } }
        }
    }

    @ViewBuilder private var discordPresenceRow: some View {
        let status = model.state.discordPresence
        if status == "Unavailable" {
            unavailable(launcherText("Discord presence"), detail: launcherText("Rich presence"))
        } else {
            let connected = status == "Connected" || status == "PublishingFailed"
            let connecting = status == "Connecting"
            let descriptions = [
                "Connected": launcherText("Shares your game version, enabled mods and play time while playing"),
                "Connecting": launcherText("Waiting for Discord authorization…"),
                "Failed": launcherText("Couldn’t connect to Discord. Try again."),
                "PublishingFailed": launcherText("Connected, but Discord couldn’t publish the game activity.")
            ]
            HStack {
                settingCopy(launcherText("Discord presence"), descriptions[status] ?? launcherText("Connect to share your game activity on Discord"))
                Button(connected ? launcherText("Disconnect") : connecting ? launcherText("Cancel") : launcherText("Connect Discord")) {
                    model.send("discordPresence")
                }
                .accessibilityIdentifier("discord.presence")
            }.padding(16)
        }
    }

    @ViewBuilder private var settingsPage: some View {
        VStack(alignment: .leading, spacing: 18) {
            switch settingTab {
            case "Appearance":
                Text(launcherText("Appearance")).font(.headline)
                panel {
                    VStack(spacing: 0) {
                        HStack {
                            settingCopy(launcherText("Theme"), launcherText("Launcher appearance"))
                            Picker(launcherText("Theme"), selection: $theme) { ForEach(["System", "Light", "Dark"], id: \.self) { Text(launcherText($0)) } }.labelsHidden() // Launcher translation keys
                        }.padding(16)
                        Divider().overlay(palette.line)
                        PocketAppearanceSettings()
                        Divider().overlay(palette.line)
                        Toggle(isOn: $motion) { settingCopy(launcherText("Animations"), launcherText("Respect Reduce Motion")) }.padding(16)
                        supported(launcherText("Launcher orientation"), detail: launcherText("Follows the device in portrait and landscape"))
                        PocketLanguageSetting().padding(16)
                        unavailable(launcherText("Quick tools"), detail: launcherText("Customize the dashboard"))
                    }
                }
            case "Game & runtime":
                gameSelector
                runtimeControls
                panel {
                    VStack(spacing: 0) {
                        unavailable(launcherText("CPU scheduling"), detail: launcherText("Performance-core preference"))
                        unavailable(launcherText("Launch arguments"), detail: launcherText("Custom parameters"))
                        discordPresenceRow
                        supported(launcherText("Memory allocation"), detail: launcherText("Existing automatic JIT memory budget; iOS manages JITless memory"))
                        unavailable(launcherText("Custom memory limits"), detail: launcherText("Manual process-budget setting"))
                    }
                }
                settingsGroup("runtime")
            case "Rendering":
                gameSelector
                settingsGroup("rendering")
                panel { VStack(spacing: 0) {
                    unavailable(launcherText("Renderer plugins"), detail: launcherText("External graphics backends"))
                    unavailable(launcherText("GLES offscreen optimization"), detail: launcherText("Experimental discard targets"))
                } }
            case "Touch & input": gameSelector; settingsGroup("input"); settingsGroup("touch"); settingsGroup("controller")
            case "Patches":
                panel {
                    VStack(spacing: 0) {
                        supported(launcherText("Built-in compatibility"), detail: launcherText("Supplied with the existing prepared game; no separate installation"))
                        supported(launcherText("XR streaming"), detail: launcherText("Original image and font streaming"))
                        supported(launcherText("Managed hooks & IL fallback"), detail: launcherText("Existing supported On hooks and warning-only IL subscriptions"))
                        supported(launcherText("Terrain and HDR support"), detail: launcherText("Approved terrain fix and HDR path in the prepared Preview runtime"))
                        unavailable(launcherText("Optional patch packages"), detail: launcherText("Importing and toggling additional patch packages in the launcher"))
                    }
                }
            case "Storage & downloads":
                panel {
                    VStack(alignment: .leading, spacing: 12) {
                        Text(launcherText("Game directory")).font(.headline)
                        Text(model.state.dataLocation).font(.system(size: 12)).textSelection(.enabled)
                        Text("Open Files → On My iPhone/iPad → \(model.state.name). Saves and mods remain in their existing locations.").font(.caption).foregroundStyle(palette.muted)
                        action(launcherText("Import game ZIP / folder"), icon: "folder.badge.plus", type: "importFolder")
                        action(launcherText("Refresh library"), icon: "arrow.clockwise", type: "refresh")
                    }.padding(16)
                }
                panel { VStack(spacing: 0) {
                    supported(launcherText("Game files, players & worlds"), detail: "Available in Files → On My iPhone/iPad → \(model.state.name)")
                    unavailable(launcherText("Storage usage & cleanup"), detail: launcherText("Cache management"))
                    unavailable(launcherText("Download settings"), detail: launcherText("Queue, concurrency and speed limits"))
                    HStack {
                        settingCopy(launcherText("Diagnostics"), launcherText("Read and share the game's existing log files"))
                        action(launcherText("View logs"), icon: "doc.text", type: "logs")
                    }.padding(16)
                } }
            default: aboutContent
            }
        }
    }

    private let upstreamProject = "https://github.com/FireworkSky/tML-Pocket-Launcher"

    private var aboutContent: some View {
        VStack(spacing: 16) {
            panel { VStack(alignment: .leading, spacing: 0) {
                aboutHeading(launcherText("About the launcher"))
                HStack(alignment: .top, spacing: 12) {
                    asset("pocket-launcher.png").frame(width: 54, height: 54)
                    VStack(alignment: .leading, spacing: 8) {
                        Text(model.state.name).font(.headline)
                        Text(launcherText("Play Terraria and tModLoader on iOS. Install your own game resources, choose a version, and keep characters, worlds, mods and touch layouts per installation.")).font(.subheadline).foregroundStyle(palette.muted)
                        Text("iOS · \(model.state.version)").font(.caption).padding(.horizontal, 8).padding(.vertical, 4).background(palette.control,in:Capsule())
                    }
                }.padding(16)
                aboutLink("Project author", "FireworkSky develops and maintains the original launcher, adapting desktop tModLoader to Android.", "FireworkSky", "https://github.com/FireworkSky")
                aboutLink("Project repository", "Source code, build instructions and the original project’s change history.", "GitHub", upstreamProject)
                aboutLink("Contributors and credits", "Aalt-hy contributed workspace tabs, page transitions and glass panels. In-game touch controls are based on yu’s MobileJoystick; parts of the Android adaptation come from RotatingartLauncher.", "View contributions", upstreamProject + "/graphs/contributors")
                aboutLink("First time using the launcher", "The upstream guide explains game resources, first launch and adding mods.", "Read the getting-started guide", upstreamProject + "/blob/HEAD/docs/getting-started.md")
                HStack(alignment: .top) {
                    settingCopy(launcherText("Version and runtime"), "\(model.state.name) \(model.state.version)\n\(Bundle.main.bundleIdentifier ?? "")\niOS \(UIDevice.current.systemVersion)\nSelected game: \(selected?.title ?? "None")\nRuntime: \(model.state.runtime)")
                }.padding(16)
            } }
            panel { VStack(alignment: .leading, spacing: 0) {
                aboutHeading(launcherText("Community"))
                aboutLink("QQ group", "Join tML Pocket Launcher QQ Group 1 to compare mod setups, share touch layouts or get help with installation.", "Join the QQ group", "https://qm.qq.com/q/260HNI4rsU")
                aboutLink("Discord", "Compare notes with other players. Share your device model, mod version and screenshots.", "Join Discord", "https://discord.gg/EzChN5tDW")
                aboutLink("Report a problem or suggest a change", "Search existing upstream issues and include reproducible steps when reporting a problem.", "View GitHub Issues", upstreamProject + "/issues")
            } }
            panel { VStack(alignment: .leading, spacing: 0) {
                aboutHeading(launcherText("Support us"))
                aboutLink("Sponsorship", "You can voluntarily support the original project through FireworkSky’s Afdian page.", "Support on Afdian", "https://ifdian.net/a/FireworkSky")
                aboutLink("Contribute to the project", "Share documentation changes, code patches or device test results.", "Read the contribution guide", upstreamProject + "/blob/HEAD/CONTRIBUTING.md")
                HStack { settingCopy(launcherText("Supporters"), launcherText("Thank you to players supporting development.")); Spacer(); Text(launcherText("No public list yet")).font(.caption).foregroundStyle(palette.muted) }.padding(16)
            } }
            panel { VStack(alignment: .leading, spacing: 0) {
                aboutHeading(launcherText("Logs and licenses"))
                HStack {
                    settingCopy(launcherText("Diagnostic logs"), launcherText("Game run reports, crash recovery, iOS device details and JIT/JITless runtime metadata."))
                    action(launcherText("View logs"), icon:"doc.text",type:"logs")
                }.padding(16)
                HStack {
                    settingCopy(launcherText("Open source and licenses"), launcherText("TMLPocket project license and the notices bundled with this iOS launcher. Available offline."))
                    Button(launcherText("About & licenses")) { sheet = "About & licenses" }.accessibilityIdentifier("about.licenses")
                }.padding(16)
                DisclosureGroup(launcherText("Legal notice and usage notes")) {
                    VStack(alignment: .leading, spacing: 10) {
                        Text(launcherText("Terraria and third-party assets and trademarks belong to their respective owners. Supply your own game files."))
                        Text(launcherText("This port retains the project’s GPLv3 license. Third-party components retain their own license terms; read the bundled texts in About & licenses."))
                        Text(launcherText("Check game and mod compatibility before importing. Back up characters and worlds before updating games, changing mods or clearing application data."))
                    }.font(.subheadline).foregroundStyle(palette.muted).padding(.top, 8)
                }.padding(16)
            } }
        }
    }

    private func aboutHeading(_ title: String) -> some View {
        Text(title).font(.headline).padding(16)
    }

    private func aboutLink(_ title:String,_ detail:String,_ label:String,_ address:String) -> some View {
        ViewThatFits(in: .horizontal) {
            HStack(alignment: .center, spacing: 18) {
                settingCopy(title, detail).frame(minWidth: 190, maxWidth: .infinity, alignment: .leading)
                Link(label,destination:URL(string:address)!).fixedSize(horizontal:true,vertical:false)
            }
            VStack(alignment: .leading, spacing: 10) {
                settingCopy(title,detail)
                Link(label,destination:URL(string:address)!)
            }
        }.font(.subheadline).padding(16)
            .overlay(alignment:.top) {palette.line.opacity(0.5).frame(height:1)}
    }

    private var gameSelector: some View {
        HStack {
            Text(launcherText("Game")).font(.headline)
            Spacer()
            if model.state.games.isEmpty { Text(launcherText("Import a game first")).foregroundStyle(palette.muted) }
            else {
                Picker(launcherText("Game"), selection: Binding(get: { model.state.selectedID }, set: { model.send("select", id: $0) })) {
                    ForEach(model.state.games) { Text($0.title + " · " + $0.folder).tag($0.id) }
                }.labelsHidden()
            }
        }
    }

    private var runtimeControls: some View {
        panel {
            VStack(alignment: .leading, spacing: 0) {
                HStack {
                    settingCopy(launcherText("Game runtime"), model.state.jitEnabled ? launcherText("JIT enabled") : model.state.runtime == "JIT" ? launcherText("JIT selected · use StikDebug") : launcherText("JITless selected"))
                    Picker(launcherText("Runtime"), selection: Binding(get: { model.state.runtime }, set: { model.send("runtime", value: $0) })) {
                        ForEach(model.state.runtimeModes, id: \.self) { Text($0).tag($0) }
                    }.labelsHidden().disabled(selected == nil).accessibilityIdentifier("runtime.mode")
                }.padding(16)
                HStack(alignment: .center, spacing: 12) {
                    Text(model.state.runtimeNote)
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    if let jitScript = Bundle.main.url(forResource: "tml-jit26", withExtension: "js", subdirectory: "JIT") {
                        ShareLink(item: jitScript) {
                            Image(systemName: "square.and.arrow.up")
                                .frame(minWidth: 44, minHeight: 44)
                        }
                        .buttonStyle(.bordered)
                        .accessibilityLabel("Share tml-jit26.js")
                    }
                }
                .padding(.horizontal, 16)
                .padding(.bottom, 16)
            }
        }
    }

    @ViewBuilder private func settingsGroup(_ group: String) -> some View {
        let entries = model.state.settings.filter { $0.group == group }
        if !entries.isEmpty {
            let headings = ["input": launcherText("Input"), "touch": launcherText("Touch bindings"),
                            "controller": launcherText("Controller shortcuts"), "rendering": launcherText("Game rendering"),
                            "runtime": launcherText("Performance")]
            Text(headings[group] ?? group).font(.headline)
            panel {
                VStack(spacing: 0) {
                    ForEach(entries) { setting in
                        HStack(spacing: 12) {
                            settingCopy(launcherText(setting.title), launcherText(
                                setting.id == "TextureMemory" ? "Metal only. Explicit formats keep original pixels when packing would change them. Applies next launch." : "Saved for the selected game"))
                            if setting.options.isEmpty {
                                Button(setting.value.isEmpty ? launcherText("Unassigned") : setting.value) { bindingText = setting.value; binding = setting }
                                    .frame(minHeight: 44)
                            } else {
                                Picker(launcherText(setting.title), selection: Binding(get: { setting.value }, set: { value in
                                    if value == "Custom…" { bindingText = "1"; binding = setting }
                                    else { model.send("setting", id: setting.id, value: value) }
                                })) {
                                    ForEach(setting.options, id: \.self) { Text(launcherText($0)).tag($0) }
                                    if !setting.options.contains(setting.value) { Text(setting.value).tag(setting.value) }
                                }.labelsHidden()
                            }
                        }.padding(.horizontal, 16).padding(.vertical, 6)
                            .accessibilityIdentifier("setting.\(setting.id)")
                        if setting.id != entries.last?.id { Divider().overlay(palette.line) }
                    }
                }
            }
        }
    }

    private func launchDock(portrait: Bool) -> some View {
        HStack(spacing: 12) {
            if !portrait {
                Button { page = .games; gameTab = "Terraria" } label: {
                    HStack(spacing: 10) {
                        asset("terraria.png").frame(width: 32, height: 32)
                        VStack(alignment: .leading, spacing: 4) {
                            Text(launcherText("Terraria assets")).font(.system(size: 12, weight: .semibold))
                            Text(launcherText("Imported games")).font(.system(size: 10)).foregroundStyle(palette.muted)
                        }
                        Image(systemName: "chevron.right").font(.caption)
                    }
                }.buttonStyle(.plain)
                Spacer(minLength: 12)
            }
            Button { sheet = "Select game" } label: {
                HStack(spacing: 10) {
                    asset("tmodloader.png").frame(width: 36, height: 36)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(selected?.folder ?? launcherText("Not installed")).font(.system(size: 10)).foregroundStyle(palette.muted).lineLimit(1)
                        Text(selected?.title ?? launcherText("Select version")).font(.system(size: 13, weight: .semibold)).lineLimit(1).minimumScaleFactor(0.65)
                    }
                    Spacer(minLength: 4)
                    Image(systemName: "chevron.right").font(.caption)
                }.padding(10).frame(minHeight: 58)
                    .background(palette.control, in: RoundedRectangle(cornerRadius: 6))
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.edge, lineWidth: 2))
            }.buttonStyle(.plain).frame(maxWidth: portrait ? .infinity : 220).accessibilityIdentifier("launch.selectGame")
            Button {
                if selected == nil { model.send("importFolder") }
                else { model.send("launch") }
            } label: {
                Label(selected == nil ? "Prepare" : "Launch", systemImage: selected == nil ? "plus" : "play.fill")
                    .font(.system(size: 17, weight: .bold))
                    .frame(maxWidth: .infinity).frame(height: 58)
                    .background(LinearGradient(colors: [palette.launch, palette.control], startPoint: .top, endPoint: .bottom), in: RoundedRectangle(cornerRadius: 6))
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.edge, lineWidth: 2))
            }.buttonStyle(.plain).frame(maxWidth: portrait ? 150 : 180).disabled(model.state.busy).accessibilityIdentifier("launch.play")
        }.padding(.horizontal, portrait ? 16 : 24).padding(.vertical, 12).background { PocketSurface(style:interfaceStyle,fill:palette.nav,edge:palette.line,light:palette.light,radius:0) }
    }

    @ViewBuilder private var sheetContent: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    switch sheet {
                    case "About & licenses": PocketLicenseContents(name:model.state.name,version:model.state.version)
                    case "Select game": gameSelector
                    case "Downloads":
                        PocketStoreProgress(model:model)
                        Text(workshopState.message?.isEmpty == false ? workshopState.message! : "No active mod downloads.")
                        if let error = workshopState.error, !error.isEmpty { Text(error).foregroundStyle(.red).textSelection(.enabled) }
                        if workshopState.downloading == true {
                            if let percent = workshopState.progress, percent >= 0 { ProgressView(value: Double(percent), total: 100) } else { ProgressView() }
                            Button(launcherText("Cancel download"), role: .cancel) { model.send("workshopCancel") }
                        }
                        Button(launcherText("Browse mods")) { sheet = nil; page = .mods; modTab = "Download" }
                    case "Help":
                        Text(launcherText("Import a prepared game folder in Games, select it in the launch dock, then Launch. Import .tmod files in Mods. Input and display settings are saved per game."))
                        Text(launcherText("Features labeled [not implemented] have no backend action."))
                    default:
                        Text(launcherText("[not implemented]")).font(.headline)
                        Text(sheet == "Downloads" ? "Store downloads, release downloads and Workshop tasks are not connected." : "Launcher announcements are not connected.")
                    }
                }.padding(24)
            }.background(palette.bg).foregroundStyle(palette.text)
                .navigationTitle(launcherText(sheet ?? "Launcher")).navigationBarTitleDisplayMode(.inline)
                .toolbar { ToolbarItem(placement: .confirmationAction) { Button(launcherText("Done")) { sheet = nil } } }
        }.tint(palette.accent).preferredColorScheme(palette.light ? .light : .dark)
    }

    private func panel<Content: View>(@ViewBuilder _ content: () -> Content) -> some View {
        content().frame(maxWidth: .infinity, alignment: .leading)
            .background { PocketSurface(style:interfaceStyle,fill:palette.surface,edge:palette.edge,light:palette.light,radius:interfaceStyle == "tml" ? 6:20) }
            .clipShape(RoundedRectangle(cornerRadius:interfaceStyle == "tml" ? 6:20))
            .shadow(color:palette.edge.opacity(interfaceStyle == "tml" ? 0.4:0.12),radius:interfaceStyle == "tml" ? 0:16,x:0,y:interfaceStyle == "tml" ? 2:8)
    }

    private func editionAction(_ title: String, icon: String, tint: Color) -> some View {
        HStack(spacing: 14) {
            Image(systemName: icon).font(.system(size: 23))
            VStack(alignment: .leading, spacing: 6) {
                Text(title).font(.system(size: 17))
                Text(launcherText("[not implemented]")).font(.system(size: 11)).foregroundStyle(palette.muted)
            }
            Spacer(minLength: 0)
        }.padding(18).frame(maxWidth: .infinity, minHeight: 100)
            .background(tint, in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.control, lineWidth: 6))
    }

    private func setupRow(_ title: String, detail: String, image: String? = nil, symbol: String = "", ready: Bool, action: @escaping () -> Void) -> AnyView {
        AnyView(Button(action: action) {
            HStack(spacing: 12) {
                Group { if let image { asset(image) } else { Image(systemName: symbol).font(.system(size: 21)) } }.frame(width: 34, height: 34)
                VStack(alignment: .leading, spacing: 4) { Text(title).font(.system(size: 13, weight: .semibold)); Text(detail).font(.system(size: 11)).foregroundStyle(palette.muted) }
                Spacer()
                Image(systemName: ready ? "checkmark" : "chevron.right").foregroundStyle(palette.accent)
            }.padding(.horizontal, 12).frame(minHeight: 62).contentShape(Rectangle())
        }.buttonStyle(.plain).overlay(alignment: .top) { palette.line.opacity(0.6).frame(height: 1) })
    }

    private func tool(_ title: String, detail: String, icon: String, available: Bool = true, action: @escaping () -> Void = {}) -> AnyView {
        AnyView(Button(action: action) {
            VStack(alignment: .leading, spacing: 12) {
                if icon == "puzzlepiece.extension" || icon == "slider.horizontal.3" {
                    asset(icon == "puzzlepiece.extension" ? "nav-mods.png" : "nav-controls.png").renderingMode(.template)
                        .frame(width: 23, height: 23).foregroundStyle(palette.accent)
                } else { Image(systemName: icon).font(.system(size: 23)).foregroundStyle(palette.accent) }
                VStack(alignment: .leading, spacing: 4) {
                    Text(title).font(.system(size: 13, weight: .semibold))
                    Text(detail).font(.system(size: 11)).foregroundStyle(palette.muted)
                }
                Spacer(minLength: 0)
            }.padding(16).frame(maxWidth: .infinity, minHeight: 112, alignment: .topLeading)
                .background(palette.control, in: RoundedRectangle(cornerRadius: 6))
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.edge, lineWidth: 2))
        }.buttonStyle(.plain).disabled(!available))
    }

    private func unavailable(_ title: String, detail: String) -> some View {
        HStack(alignment: .center, spacing: 12) {
            settingCopy(title, detail)
            Spacer(minLength: 0)
            Text(launcherText("[not implemented]")).font(.system(size: 10)).foregroundStyle(palette.muted).fixedSize(horizontal: false, vertical: true)
        }.padding(16).overlay(alignment: .bottom) { palette.line.opacity(0.5).frame(height: 1) }
    }

    private func supported(_ title: String, detail: String) -> some View {
        HStack(spacing: 12) {
            settingCopy(title, detail)
            Image(systemName: "checkmark").foregroundStyle(palette.accent).accessibilityLabel(launcherText("Available"))
        }.padding(16).overlay(alignment: .bottom) { palette.line.opacity(0.5).frame(height: 1) }
    }

    private func settingCopy(_ title: String, _ detail: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.system(size: 13, weight: .medium))
            Text(detail).font(.system(size: 11)).foregroundStyle(palette.muted)
        }.frame(maxWidth: .infinity, alignment: .leading)
    }

    private func empty(_ title: String, icon: String, detail: String) -> some View {
        panel {
            VStack(spacing: 12) {
                Image(systemName: icon).font(.system(size: 32)).foregroundStyle(palette.accent)
                Text(title).font(.headline).multilineTextAlignment(.center)
                Text(detail).font(.system(size: 12)).foregroundStyle(palette.muted).multilineTextAlignment(.center)
            }.padding(32).frame(maxWidth: .infinity)
        }
    }

    private func action(_ title: String, icon: String, type: String, enabled: Bool = true) -> some View {
        Button { model.send(type) } label: {
            Label(title, systemImage: icon).font(.system(size: 12, weight: .medium))
                .padding(.horizontal, 12).frame(minHeight: 44)
                .background(palette.control, in: RoundedRectangle(cornerRadius: 6))
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.line, lineWidth: 1))
        }.buttonStyle(.plain).disabled(!enabled || model.state.busy)
    }

    private func asset(_ name: String) -> Image {
        if let image = UIImage(named: "Assets/PocketLauncher/" + name) {
            return Image(uiImage: image).resizable()
        }
        return Image(systemName: "gamecontroller").resizable()
    }
}

private struct PocketSteamStatus: Decodable {
    var phase: String?; var message: String?; var account: String?; var owned: Bool?; var canReconnect: Bool?; var diagnostics: String?
}
private struct PocketStoreDepot: Decodable {let id: UInt32;let manifest:String}
private struct PocketStoreBranch: Decodable, Identifiable {let id:String;let name:String;let description:String;let build:String;let depots:[PocketStoreDepot]}
private struct PocketStoreRelease: Decodable, Identifiable {let id:String;let name:String;let version:String;let preview:Bool;let size:Int64;let supported:Bool;let terrariaVersion:String?}
private struct PocketStoreInstall: Decodable, Identifiable {let id:String;let kind:String;let name:String;let version:String;let ready:Bool;let compatibility:String;let active:Bool}
private struct PocketStoreState: Decodable {
    var steam:PocketSteamStatus?;var branches:[PocketStoreBranch]?;var releases:[PocketStoreRelease]?;var installed:[PocketStoreInstall]?
    var working:Bool?;var loading:Bool?;var message:String?;var error:String?;var progress:Int?;var releasePage:Int?;var moreReleases:Bool?
    @MainActor static func read(_ model:LauncherModel)->PocketStoreState {(try? JSONDecoder().decode(Self.self,from:Data(model.state.store.utf8))) ?? Self()}
}
@MainActor private struct PocketStoreProgress: View {
    @Environment(\.launcherText) private var launcherText
    @ObservedObject var model:LauncherModel
    var state:PocketStoreState { .read(model) }
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            if let message=state.message,!message.isEmpty {Text(message).font(.callout)}
            if let error=state.error,!error.isEmpty {Text(error).foregroundStyle(.red).textSelection(.enabled)}
            if state.working==true {
                if let progress=state.progress,progress>=0 {ProgressView(value:Double(progress),total:100)}else {ProgressView()}
                Button(launcherText("Cancel game installation"),role:.cancel){model.send("storeCancel")}.accessibilityIdentifier("store.cancel")
            }
        }
    }
}
@MainActor private struct PocketStorePanel: View {
    @Environment(\.launcherText) private var launcherText
    @ObservedObject var model:LauncherModel
    let kind:String
    @State private var username=""
    @State private var password=""
    @State private var guardCode=""
    @State private var remember=false
    @State private var branch="public"
    @State private var releaseTag="v2026.03.3.0"
    @State private var releaseEngine = ""
    @State private var releaseChannel = ""
    @State private var knownReleaseEngines: Set<String> = ["1.3.5.3", "1.4.3", "1.4.4"]
    @State private var uninstallID=""
    @State private var uninstallName=""
    @State private var confirmUninstall=false
    var state:PocketStoreState {.read(model)}
    var steam:PocketSteamStatus {state.steam ?? PocketSteamStatus()}
    var phase:String {steam.phase ?? "signedOut"}
    var working:Bool {state.working==true}
    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            PocketStoreProgress(model:model)
            Text(launcherText("Installed versions")).font(.headline)
            let installed=(state.installed ?? []).filter{$0.kind==kind}
            if installed.isEmpty {Text(launcherText("No downloaded versions yet.")).foregroundStyle(.secondary)}
            ForEach(installed){item in
                HStack(alignment:.top) {
                    VStack(alignment:.leading,spacing:4){Text(item.name).fontWeight(.semibold);Text(item.compatibility).font(.caption).foregroundStyle(.secondary)}
                    Spacer()
                    Button(item.active ? launcherText("Active"):(item.ready || kind != "tml") ? "Use":"Prepare & use"){model.send("storeActivate",id:item.id)}.disabled(working||item.active).accessibilityIdentifier("store.activate.\(item.id)")
                    Button(launcherText("Uninstall"),role:.destructive){uninstallID=item.id;uninstallName=item.name;confirmUninstall=true}.disabled(working||item.active).accessibilityIdentifier("store.uninstall.\(item.id)")
                }.padding(.vertical,6)
            }
            Text(launcherText("Versions install separately. Activating a version keeps the previous game folder as a recoverable backup. Saves and mods stay in their data folders; downloaded tML versions use separate save folders.")).font(.caption).foregroundStyle(.secondary)
            Divider()
            if kind=="terraria" {steamSection}else {releaseSection}
        }.padding(16).background(.thinMaterial,in:RoundedRectangle(cornerRadius:12))
        .confirmationDialog("Uninstall \(uninstallName)?",isPresented:$confirmUninstall,titleVisibility:.visible) {
            Button(launcherText("Uninstall"),role:.destructive){model.send("storeUninstall",id:uninstallID)}
            Button(launcherText("Cancel"),role:.cancel){}
        } message: {Text(launcherText("Removes this version’s game files and installation backups. Saves and mods are kept. The active version cannot be uninstalled."))}
        .onChange(of:phase){value in if value=="ready"&&(state.branches ?? []).isEmpty{model.send("storeBranches")}}
        .onAppear { if kind=="tml"&&(state.releases ?? []).isEmpty {model.send("storeReleases",id:"1")}else if phase=="ready"&&(state.branches ?? []).isEmpty {model.send("storeBranches")} }
    }
    @ViewBuilder var steamSection:some View {
        Text(launcherText("Steam · Terraria")).font(.title3.bold())
        Text(steam.message ?? launcherText("Sign in to download Terraria from your Steam library.")).foregroundStyle(.secondary)
        if phase=="signedOut"||phase=="error"||phase=="disconnected" {
            TextField(launcherText("Steam account name"),text:$username).textContentType(.username).textInputAutocapitalization(.never).autocorrectionDisabled().textFieldStyle(.roundedBorder).accessibilityIdentifier("store.steam.username")
            SecureField(launcherText("Steam password"),text:$password).textContentType(.password).textFieldStyle(.roundedBorder).privacySensitive().accessibilityIdentifier("store.steam.password")
            Toggle(launcherText("Remember this account in iOS Keychain"),isOn:$remember)
            HStack {
                Button(launcherText("Sign in to Steam")) {
                    let data=try? JSONSerialization.data(withJSONObject:["username":username,"password":password,"remember":remember]);password=""
                    if let data=data,let json=String(data:data,encoding:.utf8){model.send("storeLogin",value:json)}
                }.disabled(username.isEmpty||password.isEmpty).accessibilityIdentifier("store.steam.login")
                if steam.canReconnect==true {Button(launcherText("Reconnect")){model.send("storeReconnect")}}
            }
        } else if phase=="email"||phase=="device" {
            TextField(launcherText("Steam Guard code"),text:$guardCode).textContentType(.oneTimeCode).textInputAutocapitalization(.characters).autocorrectionDisabled().textFieldStyle(.roundedBorder).accessibilityIdentifier("store.steam.guard")
            Button(launcherText("Submit code")){model.send("storeGuard",value:guardCode);guardCode=""}.accessibilityIdentifier("store.steam.submitGuard")
        } else if phase=="ready" {
            HStack{Text(steam.account ?? launcherText("Signed in"));Spacer();Button(launcherText("Sign out")){model.send("storeLogout")}.disabled(working)}
            if steam.owned==true {
                HStack{Text(launcherText("Terraria versions")).font(.headline);Spacer();Button(launcherText("Refresh versions")){model.send("storeBranches")}.disabled(state.loading==true)}
                if !(state.branches ?? []).isEmpty {
                    Picker(launcherText("Version"),selection:$branch){ForEach(state.branches ?? []){item in Text(item.name+" · build "+item.build).tag(item.id)}}.pickerStyle(.menu).accessibilityIdentifier("store.steam.version")
                    if let selected=(state.branches ?? []).first(where:{$0.id==branch}) {
                        if !selected.description.isEmpty {Text(selected.description).font(.caption)}
                        Button(launcherText("Download Terraria")){model.send("storeInstallSteam",id:branch)}.disabled(working).buttonStyle(.borderedProminent).accessibilityIdentifier("store.steam.download")
                    }
                }
                Text(launcherText("Lists all versions Steam publishes for this account. Downloads require Terraria ownership and verify every file.")).font(.caption).foregroundStyle(.secondary)
            }
        } else {ProgressView();Button(launcherText("Cancel sign-in")){model.send("storeLogout")}}
        if let diagnostics=steam.diagnostics,!diagnostics.isEmpty {DisclosureGroup(launcherText("Connection diagnostics")){Text(diagnostics).font(.caption.monospaced()).textSelection(.enabled)}}
    }
    @ViewBuilder var releaseSection:some View {
        HStack{Text(launcherText("tModLoader · GitHub releases")).font(.title3.bold());Spacer();Button(launcherText("Refresh releases")){model.send("storeReleases",id:"1")}.disabled(state.loading==true).accessibilityIdentifier("store.tml.refresh")}
        Text(launcherText("tML includes its own Terraria engine; the installed PC game supplies assets. Releases are prepared automatically on this device, including compatible PocketUIBridge hooks. Patch targets and bridge APIs are checked before activation.")).font(.caption).foregroundStyle(.secondary)
        HStack{TextField(launcherText("Release tag, e.g. v2026.03.3.0"),text:$releaseTag).textInputAutocapitalization(.never).autocorrectionDisabled().textFieldStyle(.roundedBorder);Button(launcherText("Download tag")){model.send("storeInstallTml",id:releaseTag)}.disabled(working||releaseTag.isEmpty)}
        Button(launcherText("Download Legacy v0.11.8.11")) {
            model.send("storeInstallTml", id: "v0.11.8.11")
        }
        .disabled(working)
        .accessibilityIdentifier("store.tml.download.legacyPinned")
        ViewThatFits(in: .horizontal) {
            HStack { releaseFilters }
            VStack(alignment: .leading) { releaseFilters }
        }
        if state.loading==true { ProgressView() }
        let releases = (state.releases ?? []).filter { release in
            (releaseEngine.isEmpty || release.terrariaVersion == releaseEngine) &&
            (releaseChannel.isEmpty || release.preview == (releaseChannel == "prerelease"))
        }
        if releases.isEmpty && state.loading != true {
            Text(launcherText("No matching releases on this page.")).foregroundStyle(.secondary)
        }
        ForEach(releases) { release in
            HStack {
                VStack(alignment: .leading, spacing: 6) {
                    Text(release.name).fontWeight(.medium)
                    releaseBadge(release.preview ? launcherText("Prerelease") : launcherText("Stable"),
                                 color: release.preview ? .red : .green)
                    Text(ByteCountFormatter.string(fromByteCount: release.size, countStyle: .file))
                        .font(.caption).foregroundStyle(.secondary)
                }
                Spacer(minLength: 8)
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 8) { releaseDownload(release) }
                    VStack(alignment: .trailing, spacing: 6) { releaseDownload(release) }
                }
            }.padding(.vertical,6)
        }
        HStack{Button(launcherText("Previous")){model.send("storeReleases",id:String(max(1,(state.releasePage ?? 1)-1)))}.disabled((state.releasePage ?? 1)<=1||state.loading==true);Text(launcherText("Page {value}", value: String(state.releasePage ?? 1)));Button(launcherText("Next")){model.send("storeReleases",id:String((state.releasePage ?? 1)+1))}.disabled(state.moreReleases==false||state.loading==true)}
            .onAppear { knownReleaseEngines.formUnion((state.releases ?? []).compactMap(\.terrariaVersion)) }
            .onChange(of: (state.releases ?? []).compactMap(\.terrariaVersion)) { versions in
                knownReleaseEngines.formUnion(versions)
            }
    }

    @ViewBuilder private var releaseFilters: some View {
        Picker(launcherText("Terraria version"), selection: $releaseEngine) {
            Text(launcherText("All versions")).tag("")
            ForEach(knownReleaseEngines.sorted(by: { $0.compare($1, options: .numeric) == .orderedAscending }), id: \.self) { version in
                Text(verbatim: version).tag(version)
            }
        }.accessibilityIdentifier("store.tml.filter.terraria")
        Picker(launcherText("Release channel"), selection: $releaseChannel) {
            Text(launcherText("All channels")).tag("")
            Text(launcherText("Stable")).tag("stable")
            Text(launcherText("Prerelease")).tag("prerelease")
        }.accessibilityIdentifier("store.tml.filter.channel")
    }

    @ViewBuilder private func releaseDownload(_ release: PocketStoreRelease) -> some View {
        let engine = release.terrariaVersion.map { launcherText("Terraria {value}", value: $0) }
            ?? launcherText("Terraria engine unknown")
        releaseBadge(engine, color: .secondary)
            .fixedSize(horizontal: true, vertical: false)
            .accessibilityIdentifier("store.tml.engine.\(release.id)")
        Button(launcherText("Download")) { model.send("storeInstallTml", id: release.id) }
            .disabled(working)
            .accessibilityIdentifier("store.tml.download.\(release.id)")
    }

    private func releaseBadge(_ title: String, color: Color) -> some View {
        Text(title)
            .font(.caption.weight(.semibold))
            .foregroundStyle(color)
            .padding(.horizontal, 8).padding(.vertical, 3)
            .background(color.opacity(0.15), in: Capsule())
    }
}
