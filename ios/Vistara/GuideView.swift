import SwiftUI

/// Three short pages for somebody who has never scanned anything.
struct GuideView: View {
    let way: Way
    @State var page = 0
    let onStart: () -> Void
    let onClose: () -> Void

    @EnvironmentObject private var settings: Settings

    private var texts: [String] { ["guide.prepare", way == .photos ? "guide.walk.photos" : "guide.walk", "guide.room"] }

    var body: some View {
        NavigationStack {
            TabView(selection: $page) {
                ForEach(texts.indices, id: \.self) { index in
                    // Very large letters need more than one screen.
                    ScrollView {
                        VStack(spacing: 32) {
                            drawing(index).frame(height: 220).accessibilityHidden(true)
                            Text(settings.text(texts[index])).font(.title2).multilineTextAlignment(.center)
                        }
                        .padding(.horizontal, 24).padding(.vertical, 32)
                        .frame(maxWidth: .infinity)
                    }
                    .tag(index)
                }
            }
            .tabViewStyle(.page(indexDisplayMode: .never))
            .safeAreaInset(edge: .bottom) {
                VStack(spacing: 16) {
                    dots
                    BigButton(settings.text(page < texts.count - 1 ? "guide.next" : "guide.start")) {
                        if page < texts.count - 1 { withAnimation { page += 1 } } else { onStart() }
                    }
                }.padding().background(.background)
            }
            .navigationTitle(settings.text("guide.title"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { Button(settings.text("scan.close"), action: onClose) }
        }
    }

    private var dots: some View {
        HStack(spacing: 10) {
            ForEach(texts.indices, id: \.self) { index in
                Circle().fill(index == page ? AnyShapeStyle(.tint) : AnyShapeStyle(.tertiary)).frame(width: 10, height: 10)
            }
        }
        .accessibilityElement()
        .accessibilityLabel("\(page + 1) / \(texts.count)")
    }

    @ViewBuilder private func drawing(_ index: Int) -> some View {
        switch index {
        case 0:
            HStack(alignment: .bottom, spacing: 24) {
                Image(systemName: "lightbulb.max.fill").foregroundStyle(.yellow)
                Image(systemName: "door.left.hand.open").foregroundStyle(.tint)
            }.font(.system(size: 110))
        case 1:
            WalkDrawing()
        default:
            Image(systemName: "checkmark.circle.fill").font(.system(size: 140)).foregroundStyle(.green)
        }
    }
}

/// A room from above, and the way along its walls.
private struct WalkDrawing: View {
    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 6).stroke(.primary, lineWidth: 8)
            // From the lower left corner once around, up to where the arrow points.
            Path { path in
                path.move(to: CGPoint(x: 42, y: 150))
                path.addLine(to: CGPoint(x: 42, y: 42))
                path.addLine(to: CGPoint(x: 238, y: 42))
                path.addLine(to: CGPoint(x: 238, y: 178))
                path.addLine(to: CGPoint(x: 108, y: 178))
            }
            .stroke(.tint, style: StrokeStyle(lineWidth: 6, lineCap: .round, lineJoin: .round, dash: [2, 14]))
            Image(systemName: "arrowtriangle.left.fill").font(.system(size: 26)).foregroundStyle(.tint).position(x: 92, y: 178)
            Image(systemName: "figure.walk").font(.system(size: 48, weight: .semibold)).foregroundStyle(.tint).position(x: 42, y: 176)
            Image(systemName: "sofa.fill").font(.system(size: 48)).foregroundStyle(.secondary).position(x: 140, y: 108)
        }
        .frame(width: 280, height: 220)
    }
}
