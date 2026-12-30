import SwiftUI

/// Sheet that turns a LiDAR scan directly into a 3D-printable STL or 3MF file on the iPhone without the Studio.
struct PrintSheet: View {
    let title: String
    let scan: Scan
    let surface: Mesh?
    let initialUseSurface: Bool

    @EnvironmentObject private var settings: Settings
    @Environment(\.dismiss) private var dismiss
    @State private var options = PrintOptions()
    @State private var build: PrintBuild?
    @State private var exportedFile: URL?
    @State private var isBuilding = true
    @State private var failed = false

    private var hasBothSources: Bool { !scan.rooms.isEmpty && surface != nil && !(surface?.faces.isEmpty ?? true) }

    var body: some View {
        NavigationStack {
            Form {
                if hasBothSources {
                    Section(settings.text("scan.view")) {
                        Picker(settings.text("scan.view"), selection: $options.useSurface) {
                            Text(settings.text("scan.view.rooms")).tag(false)
                            Text(settings.text("scan.view.surface")).tag(true)
                        }.pickerStyle(.segmented)
                    }
                }

                Section(settings.text("print.scale")) {
                    Picker(settings.text("print.scale"), selection: $options.scale) {
                        Text(settings.text("print.scale.fit")).tag(0.0)
                        Text(settings.text("print.scale.50")).tag(50.0)
                        Text(settings.text("print.scale.100")).tag(100.0)
                        Text(settings.text("print.scale.200")).tag(200.0)
                    }.pickerStyle(.segmented)
                }

                Section(settings.text("print.format")) {
                    Picker(settings.text("print.format"), selection: $options.format) {
                        Text(settings.text("print.format.3mf")).tag(PrintFormat.threeMf)
                        Text(settings.text("print.format.stl")).tag(PrintFormat.stl)
                    }.pickerStyle(.segmented)
                }

                Section {
                    if !options.useSurface && !scan.furniture.isEmpty {
                        Toggle(settings.text("print.furniture"), isOn: $options.includeFurniture)
                    }
                    Toggle(settings.text("print.ceiling"), isOn: $options.includeCeiling)
                }

                Section {
                    if isBuilding {
                        HStack(spacing: 12) {
                            ProgressView()
                            Text(settings.text("print.preparing"))
                        }
                    } else if failed {
                        Text(settings.text("print.failed")).foregroundStyle(.red)
                    } else if let build, !build.isEmpty {
                        Text(settings.text("print.size", [
                            "scale": "1:\(Int(build.scale.rounded()))",
                            "width": "\(Int(build.widthMm.rounded()))",
                            "depth": "\(Int(build.depthMm.rounded()))",
                            "height": "\(Int(build.heightMm.rounded()))",
                        ])).font(.headline)
                        Text(settings.text("print.hint")).font(.footnote).foregroundStyle(.secondary)
                    } else {
                        Text(settings.text("print.empty")).foregroundStyle(.secondary)
                    }
                }
            }
            .navigationTitle(settings.text("print.title"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(settings.text("scan.close")) { dismiss() }
                }
            }
            .safeAreaInset(edge: .bottom) {
                VStack {
                    if let url = exportedFile, !isBuilding {
                        ShareLink(item: url, preview: SharePreview(url.lastPathComponent)) {
                            Label(settings.text("print.share"), systemImage: "square.and.arrow.up")
                                .font(.headline)
                                .frame(maxWidth: .infinity, minHeight: 50)
                        }
                        .buttonStyle(.borderedProminent)
                    } else {
                        Button {} label: {
                            Text(settings.text("print.share"))
                                .font(.headline)
                                .frame(maxWidth: .infinity, minHeight: 50)
                        }
                        .buttonStyle(.borderedProminent)
                        .disabled(true)
                    }
                }
                .padding()
                .background(.bar)
            }
            .onAppear {
                options.useSurface = hasBothSources ? initialUseSurface : scan.rooms.isEmpty
            }
            .task(id: options) {
                await rebuild()
            }
        }
    }

    private func rebuild() async {
        isBuilding = true
        failed = false
        exportedFile = nil
        let current = options
        let scan = scan
        let surface = surface
        let name = PrintModel.safeFileName(title, format: current.format)
        let target = URL.temporaryDirectory.appending(path: name)
        let result: (PrintBuild, URL?) = await Task.detached(priority: .userInitiated) {
            let built = PrintModel.build(scan: scan, surface: surface, options: current)
            guard !built.isEmpty else { return (built, nil) }
            do {
                try built.write(to: target, format: current.format)
                return (built, target)
            } catch {
                return (built, nil)
            }
        }.value
        guard !Task.isCancelled else { return }
        build = result.0
        exportedFile = result.1
        failed = !result.0.isEmpty && result.1 == nil
        isBuilding = false
    }
}
