"""Copies the design boards with neutral sample file names and the bundled Figtree fonts,
and adds the Main board in the Cherry dark and Grape dark themes (MainCherry, MainGrape).

Usage: prepare-boards.py <boards html dir> <out dir> <fonts dir>
"""
import sys, glob, json, os, re
src, dst, fonts = sys.argv[1:4]
face = "".join(f"@font-face{{font-family:Figtree;font-weight:{w};src:url('file://{fonts}/Figtree-{w}.ttf')}}" for w in (400,500,600,700))
reps = [
 ("Resident.Evil.Requiem.FitGirl-DLFOX", "Godot.4.6.Demo.Projects.Collection"),
 ("Resident.Evil.Requiem.FitGirl-DL", "Godot.4.6.Demo.Projects.Collect"),
 ("FOX.part0", "ion.part0"),
 ("Udemy_Blender_Environment_Artist_Create_3D_Worlds_in_Blender", "Sintel_Open_Movie_4K_Remastered_with_Director_Commentary"),
 ("New Volume/Games/requiem", "Projects/godot/demos"),
 ("Downloads/Courses", "Videos/Open Movies"),
 ("AvaDM 3.1.0<", "AvaDM 0.4.5<"),
]
for f in glob.glob(os.path.join(src, "*.html")):
    s = open(f, encoding="utf-8").read()
    for a, b in reps: s = s.replace(a, b)
    s = s.replace("</head>", f"<style>{face}</style></head>", 1)
    open(os.path.join(dst, os.path.basename(f)), "w", encoding="utf-8").write(s)

# The Main board only uses colour variables, so another theme is its token file plus a wallpaper in its accent.
main = open(os.path.join(dst, "Main.dc.html"), encoding="utf-8").read()
for board, theme in (("MainCherry", "cherry-dark"), ("MainGrape", "grape-dark")):
    t = json.load(open(os.path.join(src, "..", f"{theme}.theme.json"), encoding="utf-8"))
    css = lambda v: f"#{v[3:]}{v[1:3]}"  # AARRGGBB to RRGGBBAA
    tokens = "".join(f"--{re.sub(r'(?<!^)(?=[A-Z])', '-', k).lower()}:{css(v)};" for k, v in t["colors"].items())
    accent, solid = t["colors"]["Accent"][3:], css(t["solidFallback"]["Glass"])
    wall = f"radial-gradient(60% 70% at 12% 12%,#{accent}70,transparent),radial-gradient(45% 55% at 90% 88%,#{accent}40,transparent),{solid}"
    s, n = re.subn(r"--glass:.*?--scrim:[^;]*;", tokens, main, count=1)
    s, m = re.subn(r"background:radial-gradient\(55%.*?#090e14", f"background:{wall}", s, count=1)
    assert n == m == 1, "Main board markup changed"
    open(os.path.join(dst, f"{board}.dc.html"), "w", encoding="utf-8").write(s)
