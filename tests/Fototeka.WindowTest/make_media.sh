#!/bin/sh
# Makes the demo pictures and videos of the window test (ffmpeg with libx264 / libx265, Python with Pillow).
# Generated only, no personal files. Videos: a magenta picture with a moving green bar in the middle, so a frame shows
# at a glance whether the video is there, in place and moving. Dates put each video between a white and a black photo.
set -e
cd "$(dirname "$0")/media"
rm -f *.jpg *.mp4
python3 - <<'P'
from PIL import Image, ImageDraw
def pic(name, date, color, size=(1600, 1200)):
    im = Image.new('RGB', size, color)
    if color not in ('white', 'black'):
        ImageDraw.Draw(im).ellipse((size[0]//4, size[1]//4, size[0]*3//4, size[1]*3//4), fill='#d8b060')
    ex = Image.Exif(); ex[0x9003] = ex[0x0132] = date
    ex.get_ifd(0x8769)[0x9003] = date
    im.save(name, quality=80, exif=ex)
pic('p01-white.jpg', '2025:09:20 12:10:00', 'white')
pic('p03-black.jpg', '2025:09:20 12:08:00', 'black')
pic('p05-white.jpg', '2025:09:20 12:06:00', 'white')
pic('p07-black.jpg', '2025:09:20 12:04:00', 'black')
pic('p09-white.jpg', '2025:09:20 12:02:00', 'white')
cols = ['#5078a0', '#508c64', '#8c6450', '#64508c', '#8c8c50', '#508c8c', '#a05078']
for i in range(14):
    pic('a%02d.jpg' % i, '2025:09:%02d 10:00:00' % (i + 2), cols[i % 7], (1600, 1200) if i % 4 else (1200, 1600))
P
video() { # name, minute, size, ffmpeg codec options…
  name=$1; min=$2; size=$3; shift 3
  h=${size#*x}
  ffmpeg -v error -y -f lavfi -i "color=0xff00ff:s=$size:r=30:d=8" -f lavfi -i "color=0x00ff00:s=40x$((h/3)):r=30:d=8" \
    -f lavfi -i "sine=f=220:d=8" -filter_complex "[0][1]overlay=x='mod(t*200,W-40)':y=(H-h)/2[v];[2]volume=0.02[a]" \
    -map '[v]' -map '[a]' -c:a aac -b:a 32k "$@" -metadata creation_time="2025-09-20T10:$min:00Z" -movflags +faststart "$name"
}
video p02-h264.mp4 09 1280x720 -c:v libx264 -pix_fmt yuv420p
video p04-hevc.mp4 07 1280x720 -c:v libx265 -x265-params log-level=error -pix_fmt yuv420p -tag:v hvc1
video tmp1.mp4 05 1280x720 -c:v libx265 -x265-params log-level=error -pix_fmt yuv420p -tag:v hvc1
video tmp2.mp4 03 1280x720 -c:v libx265 -x265-params log-level=error -pix_fmt yuv420p10le -tag:v hvc1
# the rotation phones write: landscape frames + a turn in the track header
ffmpeg -v error -y -display_rotation 90 -i tmp1.mp4 -c copy -map_metadata 0 -metadata creation_time="2025-09-20T10:05:00Z" p06-hevc-rot.mp4
ffmpeg -v error -y -display_rotation 90 -i tmp2.mp4 -c copy -map_metadata 0 -metadata creation_time="2025-09-20T10:03:00Z" p08-hevc10-rot.mp4
rm tmp1.mp4 tmp2.mp4
# a slow-motion video as Samsung marks it (SEF trailer), dated outside the p… album
video s01-slow.mp4 00 640x480 -c:v libx264 -pix_fmt yuv420p
python3 - <<'P'
body = b'\x00\x00\xa0\x08\x0f\x00\x00\x00SlowMotion_Data528:4536*'
trailer = body + b'SEFH' + bytes(20) + b'\x18\x00\x00\x00SEFT'
open('s01-slow.mp4', 'ab').write((8 + len(trailer)).to_bytes(4, 'big') + b'sefd' + trailer)
P
