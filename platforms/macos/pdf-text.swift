import AppKit
import ImageIO
import PDFKit
import Vision

func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(1)
}

func jpeg(_ image: NSImage, output: String) {
    guard let tiff = image.tiffRepresentation,
          let bitmap = NSBitmapImageRep(data: tiff),
          let jpeg = bitmap.representation(using: .jpeg, properties: [.compressionFactor: 0.88]) else {
        fail("Could not convert the selected image.")
    }
    do { try jpeg.write(to: URL(fileURLWithPath: output), options: .atomic) }
    catch { fail("Could not save the selected image.") }
}

let arguments = Array(CommandLine.arguments.dropFirst())
guard let operation = arguments.first else { fail("Choose a PDF or image.") }
if operation == "--image" {
    guard arguments.count == 3, let original = NSImage(contentsOfFile: arguments[1]),
          original.size.width > 0, original.size.height > 0 else { fail("Could not open the selected image.") }
    let edge = max(original.size.width, original.size.height)
    let scale = min(1, 1540 / edge)
    let size = NSSize(width: original.size.width * scale, height: original.size.height * scale)
    let image = NSImage(size: size)
    image.lockFocus()
    NSColor.white.setFill()
    NSBezierPath(rect: NSRect(origin: .zero, size: size)).fill()
    original.draw(in: NSRect(origin: .zero, size: size))
    image.unlockFocus()
    jpeg(image, output: arguments[2])
    if let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: arguments[2]) as CFURL, nil),
       let raster = CGImageSourceCreateImageAtIndex(source, 0, nil) {
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .fast
        try? VNImageRequestHandler(cgImage: raster).perform([request])
        print(request.results?.compactMap { $0.topCandidates(1).first?.string }.joined(separator: "\n") ?? "")
    }
} else if operation == "--render" {
    guard arguments.count == 4, let number = Int(arguments[2]), number > 0,
          let pdf = PDFDocument(url: URL(fileURLWithPath: arguments[1])), let page = pdf.page(at: number - 1) else {
        fail("The requested PDF page could not be opened.")
    }
    let box = page.bounds(for: .cropBox)
    let scale = 1540 / max(box.width, box.height, 1)
    let size = NSSize(width: max(1, box.width * scale), height: max(1, box.height * scale))
    jpeg(page.thumbnail(of: size, for: .cropBox), output: arguments[3])
} else {
    let source = operation == "--index" && arguments.count == 2 ? arguments[1] : operation
    guard let name = PDFDocument(url: URL(fileURLWithPath: source)), !name.isLocked else {
        fail("The PDF could not be opened or is password protected.")
    }
    if operation == "--index" {
        let pages = (0..<name.pageCount).map { i in
            String((name.page(at: i)?.string ?? "").prefix(12000))
        }
        do { FileHandle.standardOutput.write(try JSONEncoder().encode(pages)) }
        catch { fail("Could not index the PDF.") }
    } else {
        for i in 0..<name.pageCount {
            if let text = name.page(at: i)?.string, !text.isEmpty { print(text) }
        }
    }
}
