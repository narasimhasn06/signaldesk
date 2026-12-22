# Draws assets/brand/end-screen.png: the subscribe end screen of the hand-made Day 2 reel, without its text
# (SignalDesk mark, red SUBSCRIBE pill). The composer adds the workspace's title and handles with ffmpeg.
import math, sys
try:
    import cairo
except ImportError:
    import cairocffi as cairo
W,H=1080,1920
s=cairo.ImageSurface(cairo.FORMAT_RGB24,W,H); cr=cairo.Context(s)
g=cairo.LinearGradient(0,0,W*0.4,H); g.add_color_stop_rgb(0,0.04,0.07,0.12); g.add_color_stop_rgb(1,0.02,0.18,0.17)
cr.set_source(g); cr.paint()
# faint dot grid
cr.set_source_rgba(1,1,1,0.035)
for y in range(40,H,48):
    for x in range(40,W,48): cr.arc(x,y,2,0,2*math.pi); cr.fill()
# mark: two arcs + amber dot (the favicon), centred at (540, 640)
cx,cy=540,700
cr.set_line_cap(cairo.LINE_CAP_ROUND); cr.set_source_rgb(1,1,1)
for r,w in ((150,30),(80,30)):
    cr.set_line_width(w); cr.arc(cx,cy,r,math.pi,2*math.pi); cr.stroke()
cr.set_source_rgb(0.98,0.75,0.14); cr.arc(cx,cy,26,0,2*math.pi); cr.fill()
# SUBSCRIBE pill centred at (540, 1080)
x,y,w,h,r=540-260,1080-62,520,124,62
cr.new_sub_path(); cr.arc(x+w-r,y+r,r,-math.pi/2,0); cr.arc(x+w-r,y+h-r,r,0,math.pi/2); cr.arc(x+r,y+h-r,r,math.pi/2,math.pi); cr.arc(x+r,y+r,r,math.pi,1.5*math.pi); cr.close_path()
cr.set_source_rgb(0.90,0.13,0.13); cr.fill()
cr.select_font_face("Noto Sans",cairo.FONT_SLANT_NORMAL,cairo.FONT_WEIGHT_BOLD); cr.set_font_size(62)
xb,yb,ew,eh,_,_=cr.text_extents("SUBSCRIBE"); cr.set_source_rgb(1,1,1); cr.move_to(540-ew/2-xb,1080-eh/2-yb); cr.show_text("SUBSCRIBE")
s.write_to_png(sys.argv[1])
