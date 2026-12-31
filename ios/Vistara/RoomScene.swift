import SceneKit
import SwiftUI

/// A scene to turn with one finger and zoom with two. Surfaces are open from behind, so one looks into the rooms from outside.
struct RoomScene: UIViewRepresentable {
    let scene: SCNScene
    @EnvironmentObject private var settings: Settings

    func makeUIView(context: Context) -> SCNView {
        let view = SCNView()
        view.backgroundColor = .secondarySystemBackground
        view.allowsCameraControl = true
        view.antialiasingMode = .multisampling4X
        view.defaultCameraController.interactionMode = .orbitTurntable
        view.defaultCameraController.minimumVerticalAngle = Axis.heights.lowerBound
        view.defaultCameraController.maximumVerticalAngle = Axis.heights.upperBound

        let axes = AxesView(look: { [weak view] in view?.look(from: Axis.camera(from: $0)) }, turn: { [weak view] in view?.turn(by: $0) })
        view.addSubview(axes)
        axes.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            axes.widthAnchor.constraint(equalToConstant: AxesView.side), axes.heightAnchor.constraint(equalToConstant: AxesView.side),
            axes.topAnchor.constraint(equalTo: view.topAnchor, constant: 8), axes.rightAnchor.constraint(equalTo: view.rightAnchor, constant: -8),
        ])
        view.delegate = axes

        // Stands for the 3D view, which has nothing to read by itself and would hide the axes if it were the element.
        let whole = UIView(frame: view.bounds)
        whole.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        (whole.isUserInteractionEnabled, whole.isAccessibilityElement) = (false, true)
        view.insertSubview(whole, belowSubview: axes)
        view.accessibilityElements = [whole, axes]
        return view
    }

    func updateUIView(_ view: SCNView, context: Context) {
        let axes = view.subviews.lazy.compactMap { $0 as? AxesView }.first!
        axes.isHidden = !settings.showsAxes
        axes.describe(settings)
        (view.accessibilityElements?.first as? UIView)?.accessibilityLabel = settings.text("scan.view")

        guard view.scene !== scene else { return }
        view.scene = scene
        let (low, high) = scene.rootNode.boundingBox
        let center = SCNVector3((low.x + high.x) / 2, (low.y + high.y) / 2, (low.z + high.z) / 2)
        let size = max(simd_distance(simd_float3(low), simd_float3(high)), 1)
        let camera = SCNNode()
        camera.camera = SCNCamera()
        camera.camera!.automaticallyAdjustsZRange = true
        camera.simdPosition = simd_float3(center) + simd_normalize([-0.55, 0.85, 0.75]) * size * 1.2
        camera.look(at: center)
        view.pointOfView = camera
        view.defaultCameraController.pointOfView = camera
        view.defaultCameraController.target = center
        axes.eye = camera.simdWorldOrientation
    }

    // MARK: Scenes

    /// One colour for each kind of surface, in the order of `Mesh.classes`.
    nonisolated private static let colors: [UIColor] = [.systemGray, .init(white: 0.86, alpha: 1), .init(red: 0.76, green: 0.6, blue: 0.42, alpha: 1),
                                            .white, .systemOrange, .systemBlue, .systemCyan, .systemBrown]

    nonisolated static func surface(_ mesh: Mesh) -> SCNScene {
        var normals = [SIMD3<Float>](repeating: .zero, count: mesh.vertices.count)
        var groups = [[UInt32]](repeating: [], count: colors.count)
        for (face, kind) in zip(mesh.faces, mesh.classes) {
            let (a, b, c) = (Int(face.x), Int(face.y), Int(face.z))
            let normal = simd_cross(mesh.vertices[b] - mesh.vertices[a], mesh.vertices[c] - mesh.vertices[a])
            normals[a] += normal
            normals[b] += normal
            normals[c] += normal
            groups[min(Int(kind), colors.count - 1)] += [face.x, face.y, face.z]
        }
        let used = groups.indices.filter { !groups[$0].isEmpty }
        let geometry = SCNGeometry(
            sources: [SCNGeometrySource(vertices: mesh.vertices.map(SCNVector3.init)),
                      SCNGeometrySource(normals: normals.map { SCNVector3(simd_length($0) > 0 ? simd_normalize($0) : [0, 1, 0]) })],
            elements: used.map { SCNGeometryElement(indices: groups[$0], primitiveType: .triangles) })
        geometry.materials = used.map { material(colors[$0]) }
        let scene = litScene()
        scene.rootNode.addChildNode(SCNNode(geometry: geometry))
        return scene
    }

    /// The rooms as the photos show them. Their light is already in the pictures.
    nonisolated static func real(_ built: Built) -> SCNScene {
        let geometry = SCNGeometry(
            sources: [SCNGeometrySource(vertices: built.surface.vertices.map(SCNVector3.init)),
                      SCNGeometrySource(textureCoordinates: built.surface.spots.map { CGPoint(x: CGFloat($0.x), y: CGFloat($0.y)) })],
            elements: built.surface.parts.map { SCNGeometryElement(indices: $0, primitiveType: .triangles) })
        geometry.materials = built.pictures.map { picture in
            let material = SCNMaterial()
            material.lightingModel = .constant
            material.diffuse.contents = UIImage(contentsOfFile: picture.path)
            material.diffuse.mipFilter = .linear
            material.diffuse.maxAnisotropy = 4
            return material
        }
        let scene = SCNScene()
        scene.rootNode.addChildNode(SCNNode(geometry: geometry))
        return scene
    }

    nonisolated static func rooms(_ scan: Scan) -> SCNScene {
        let scene = litScene()
        func add(_ geometry: SCNGeometry, _ color: UIColor) -> SCNNode {
            geometry.materials = [material(color)]
            let node = SCNNode(geometry: geometry)
            scene.rootNode.addChildNode(node)
            return node
        }
        for room in scan.rooms {
            let outline = UIBezierPath()
            for (i, corner) in room.floor.enumerated() {
                let point = CGPoint(x: corner.x, y: -corner.y)
                if i == 0 { outline.move(to: point) } else { outline.addLine(to: point) }
            }
            outline.close()
            outline.flatness = 0.01
            let floor = add(SCNShape(path: outline, extrusionDepth: 0), colors[2])
            floor.eulerAngles.x = -.pi / 2
            floor.position.y = Float(room.level)

            for wall in room.walls {
                // A pane faces its positive Z, which has to be the inner side: left of the wall in the plan.
                let along = (wall.end - wall.start) / wall.length
                func pane(_ from: Double, _ to: Double, _ low: Double, _ high: Double, _ color: UIColor) {
                    guard to - from > 0.001, high - low > 0.001 else { return }
                    let node = add(SCNPlane(width: to - from, height: high - low), color)
                    let middle = wall.start + along * (from + to) / 2
                    node.position = SCNVector3(middle.x, room.level + (low + high) / 2, middle.y)
                    node.eulerAngles.y = Float(atan2(-along.y, along.x))
                }
                var at = 0.0
                for opening in wall.openings.sorted(by: { $0.offset < $1.offset }) {
                    let (near, far) = (max(at, opening.offset), opening.offset + opening.width)
                    let top = opening.sill + opening.height
                    pane(at, near, 0, room.height, colors[1])
                    pane(near, far, 0, opening.sill, colors[1])
                    pane(near, far, top, room.height, colors[1])
                    switch opening.kind {
                    case .door: pane(near, far, opening.sill, top, colors[7])
                    case .window: pane(near, far, opening.sill, top, colors[6])
                    case .passage: break
                    }
                    at = max(at, far)
                }
                pane(at, wall.length, 0, room.height, colors[1])
            }
        }
        for piece in scan.furniture {
            let size = piece.size
            let node = add(SCNBox(width: size.x, height: size.y, length: size.z, chamferRadius: min(size.min() / 4, 0.05)), colors[5])
            node.position = SCNVector3(piece.position.x, piece.position.y, piece.position.z)
            node.orientation = SCNQuaternion(piece.rotation.x, piece.rotation.y, piece.rotation.z, piece.rotation.w)
        }
        return scene
    }

    /// Bright from everywhere, and a little more from one side, so that walls and edges stand out.
    nonisolated private static func litScene() -> SCNScene {
        let scene = SCNScene()
        for (type, intensity) in [(SCNLight.LightType.ambient, 650.0), (.directional, 450)] {
            let node = SCNNode()
            node.light = SCNLight()
            node.light!.type = type
            node.light!.intensity = intensity
            node.eulerAngles = SCNVector3(-1.1, -0.5, 0)
            scene.rootNode.addChildNode(node)
        }
        return scene
    }

    nonisolated private static func material(_ color: UIColor) -> SCNMaterial {
        let material = SCNMaterial()
        material.diffuse.contents = color
        material.lightingModel = .lambert
        return material
    }
}

extension SCNView {
    func turn(by drag: CGPoint) {
        guard let camera = pointOfView else { return }
        look(from: Axis.turned(simd_normalize(camera.simdWorldPosition - simd_float3(defaultCameraController.target)), by: drag))
    }

    /// Shows the middle of the picture from the direction of the camera, as far away as before.
    func look(from way: simd_float3) {
        guard let camera = pointOfView else { return }
        defaultCameraController.stopInertia()
        let target = simd_float3(defaultCameraController.target)
        camera.simdWorldPosition = target + way * simd_distance(camera.simdWorldPosition, target)
        camera.simdLook(at: target, up: [0, 1, 0], localFront: [0, 0, -1])
        // A view that rests does not notice that its camera has moved.
        setNeedsDisplay()
    }
}
