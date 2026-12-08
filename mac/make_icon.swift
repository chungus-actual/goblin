// Draws Goblin.iconset: tools/make_icon.py's DECK plate (cut corner, bone chevron, phosphor cursor),
// inset to the macOS icon grid (an 824 pt body on a 1024 pt canvas).
// usage: swift make_icon.swift <out.iconset>
import AppKit

let out = URL(fileURLWithPath: CommandLine.arguments[1])
try? FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)

func c(_ r: Int, _ g: Int, _ b: Int) -> CGColor { CGColor(srgbRed: CGFloat(r) / 255, green: CGFloat(g) / 255, blue: CGFloat(b) / 255, alpha: 1) }
let BG = c(4, 7, 10), STROKE = c(79, 106, 98), INK = c(226, 233, 228), PHOS = c(99, 247, 166)

func draw(_ px: Int) -> Data {
    let cs = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(data: nil, width: px, height: px, bitsPerComponent: 8, bytesPerRow: 0, space: cs, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let P = CGFloat(px)
    // flip to the generator's top-left origin, then inset to the icon body
    ctx.translateBy(x: 0, y: P); ctx.scaleBy(x: 1, y: -1)
    let inset = P * 100 / 1024, N = P - inset * 2
    ctx.translateBy(x: inset, y: inset)
    let m = N * 0.04, cut = N * 0.22
    let plate = [CGPoint(x: m + cut, y: m), CGPoint(x: N - m, y: m), CGPoint(x: N - m, y: N - m), CGPoint(x: m, y: N - m), CGPoint(x: m, y: m + cut)]
    ctx.setShadow(offset: CGSize(width: 0, height: -N * 0.012), blur: N * 0.03, color: CGColor(gray: 0, alpha: 0.45))
    ctx.addLines(between: plate); ctx.closePath(); ctx.setFillColor(BG); ctx.fillPath()
    ctx.setShadow(offset: .zero, blur: 0, color: nil)
    ctx.addLines(between: plate); ctx.closePath()
    ctx.setStrokeColor(STROKE); ctx.setLineWidth(max(1, N * (px <= 32 ? 0.05 : 0.035))); ctx.setLineJoin(.round); ctx.strokePath()
    let lw = max(2, N * 0.095)
    let x0 = N * 0.25, y0 = N * 0.33
    ctx.addLines(between: [CGPoint(x: x0, y: y0), CGPoint(x: x0 + N * 0.20, y: N * 0.5), CGPoint(x: x0, y: N - y0)])
    ctx.setStrokeColor(INK); ctx.setLineWidth(lw); ctx.setLineJoin(.round); ctx.setLineCap(.butt); ctx.strokePath()
    ctx.setFillColor(PHOS); ctx.fill(CGRect(x: N * 0.53, y: N * 0.60, width: N * 0.23, height: lw * 1.15))
    let rep = NSBitmapImageRep(cgImage: ctx.makeImage()!)
    return rep.representation(using: .png, properties: [:])!
}

for s in [16, 32, 128, 256, 512] {
    try! draw(s).write(to: out.appendingPathComponent("icon_\(s)x\(s).png"))
    try! draw(s * 2).write(to: out.appendingPathComponent("icon_\(s)x\(s)@2x.png"))
}
