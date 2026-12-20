#!/usr/bin/env python3
"""Generate stand-ins for the XAML compiler's partial classes so the WinUI app's C# can be
type-checked on machines that cannot run the (Windows-only) XAML compiler. Used by
tools/check-app-csharp.sh; the real build always uses the real XAML compiler."""
import pathlib, re, sys, xml.etree.ElementTree as ET

XAML = "http://schemas.microsoft.com/winfx/2006/xaml"
PRES = "http://schemas.microsoft.com/winfx/2006/xaml/presentation"
SHAPES = {"Rectangle", "Ellipse", "Line", "Path", "Polygon", "Polyline"}
MEDIA = {"RectangleGeometry", "SolidColorBrush", "LinearGradientBrush", "RadialGradientBrush", "MicaBackdrop", "ImageBrush"}
DOCS = {"Run", "Span", "Bold", "Italic", "Hyperlink", "LineBreak"}
ROOT = {"Microsoft.UI.Xaml": {"Window", "Application", "ResourceDictionary", "ScalarTransition"}}

def ns_for(tag: str, uri: str) -> str:
    if uri.startswith("using:"):
        return uri[len("using:"):]
    if tag in SHAPES:
        return "Microsoft.UI.Xaml.Shapes"
    if tag in MEDIA:
        return "Microsoft.UI.Xaml.Media"
    if tag in DOCS:
        return "Microsoft.UI.Xaml.Documents"
    if tag in ROOT["Microsoft.UI.Xaml"]:
        return "Microsoft.UI.Xaml"
    return "Microsoft.UI.Xaml.Controls"

def main(src: str, out: str) -> None:
    out_dir = pathlib.Path(out); out_dir.mkdir(parents=True, exist_ok=True)
    for f in pathlib.Path(src).rglob("*.xaml"):
        root = ET.parse(f).getroot()
        cls = root.get(f"{{{XAML}}}Class")
        if not cls:
            continue
        ns, name = cls.rsplit(".", 1)
        uri, tag = re.match(r"\{(.*)\}(.*)", root.tag).groups()
        base = f"{ns_for(tag, uri)}.{tag}"
        fields = []
        # Names inside templates belong to each template instance; the XAML compiler makes no fields for them.
        def walk(el, in_template):
            tag = re.match(r"\{(.*)\}(.*)", el.tag).group(2)
            in_template = in_template or tag in ("DataTemplate", "ControlTemplate", "ItemsPanelTemplate")
            n = el.get(f"{{{XAML}}}Name")
            if n and not in_template:
                u, t = re.match(r"\{(.*)\}(.*)", el.tag).groups()
                fields.append(f"    internal global::{ns_for(t, u)}.{t} {n} = null!;")
            for child in el:
                walk(child, in_template)
        walk(root, False)
        has_bind = "x:Bind" in f.read_text()
        body = "\n".join(fields)
        bindings = "    private readonly __Bindings Bindings = new();\n    private sealed class __Bindings { public void Update() { } }\n" if has_bind and tag in ("Page", "Window", "UserControl") else ""
        (out_dir / f"{name}.g.cs").write_text(
            f"namespace {ns};\n#pragma warning disable\npartial class {name} : global::{base}\n{{\n{body}\n{bindings}    private void InitializeComponent() {{ }}\n}}\n")

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
