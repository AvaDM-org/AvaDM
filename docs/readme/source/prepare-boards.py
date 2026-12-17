"""Copies the design boards with neutral sample file names and the bundled Figtree fonts.

Usage: prepare-boards.py <boards html dir> <out dir> <fonts dir>
"""
import sys, glob, os
src, dst, fonts = sys.argv[1:4]
face = "".join(f"@font-face{{font-family:Figtree;font-weight:{w};src:url('file://{fonts}/Figtree-{w}.ttf')}}" for w in (400,500,600,700))
reps = [
 ("Resident.Evil.Requiem.FitGirl-DLFOX", "Godot.4.6.Demo.Projects.Collection"),
 ("Resident.Evil.Requiem.FitGirl-DL", "Godot.4.6.Demo.Projects.Collect"),
 ("FOX.part0", "ion.part0"),
 ("Udemy_Blender_Environment_Artist_Create_3D_Worlds_in_Blender", "Sintel_Open_Movie_4K_Remastered_with_Director_Commentary"),
 ("New Volume/Games/requiem", "Projects/godot/demos"),
 ("Downloads/Courses", "Videos/Open Movies"),
 ("AvaDM 3.1.0<", "AvaDM 0.4.4<"),
]
for f in glob.glob(os.path.join(src, "*.html")):
    s = open(f, encoding="utf-8").read()
    for a, b in reps: s = s.replace(a, b)
    s = s.replace("</head>", f"<style>{face}</style></head>", 1)
    open(os.path.join(dst, os.path.basename(f)), "w", encoding="utf-8").write(s)
