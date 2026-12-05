"""Produce a tiny selectable-text PDF for installer smoke tests."""
import sys
from pathlib import Path

text = b"BT /F1 12 Tf 30 100 Td (Rishi PDF import ready) Tj ET"
objects = [
    b"<< /Type /Catalog /Pages 2 0 R >>",
    b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
    b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    b"<< /Length " + str(len(text)).encode() + b" >>\nstream\n" + text + b"\nendstream",
]
pdf = b"%PDF-1.4\n"
offsets = []
for index, item in enumerate(objects, 1):
    offsets.append(len(pdf))
    pdf += f"{index} 0 obj\n".encode() + item + b"\nendobj\n"
xref = len(pdf)
pdf += b"xref\n0 6\n0000000000 65535 f \n"
pdf += b"".join(f"{offset:010} 00000 n \n".encode() for offset in offsets)
pdf += f"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
Path(sys.argv[1]).write_bytes(pdf)
