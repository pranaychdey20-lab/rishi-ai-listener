import Foundation
import PDFKit

guard CommandLine.arguments.count == 2,
      let document = PDFDocument(url: URL(fileURLWithPath: CommandLine.arguments[1])),
      !document.isLocked else {
    FileHandle.standardError.write(Data("Could not read this PDF.\n".utf8))
    exit(1)
}

for index in 0..<document.pageCount {
    if let text = document.page(at: index)?.string, !text.isEmpty {
        print("Page \(index + 1)\n\(text)\n")
    }
}
