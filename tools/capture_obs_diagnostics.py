#!/usr/bin/env python3
"""Capture OBS program frames during the two DA custom-alert diagnostics."""
import base64
import hashlib
import json
import time
from pathlib import Path

import websocket
from PIL import Image, ImageChops, ImageDraw, ImageStat

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "logs" / "da-render-capture"
OUT.mkdir(parents=True, exist_ok=True)
for old in OUT.glob("frame_*.png"):
    old.unlink()

cfg = json.load(open(r"C:\TipStreamers.bot\app\data\obs.json", encoding="utf-8-sig"))["connections"][0]
ws = websocket.create_connection("ws://%s:%s" % (cfg["host"], cfg["port"]), timeout=10)
hello = json.loads(ws.recv())["d"]
identify = {"op": 1, "d": {"rpcVersion": 1, "eventSubscriptions": 0}}
auth = hello.get("authentication")
if auth:
    secret = base64.b64encode(hashlib.sha256((cfg.get("password", "") + auth["salt"]).encode()).digest()).decode()
    identify["d"]["authentication"] = base64.b64encode(hashlib.sha256((secret + auth["challenge"]).encode()).digest()).decode()
ws.send(json.dumps(identify))
while json.loads(ws.recv())["op"] != 2:
    pass
sequence = 0


def request(kind, data=None):
    global sequence
    sequence += 1
    request_id = str(sequence)
    ws.send(json.dumps({"op": 6, "d": {"requestType": kind, "requestId": request_id, "requestData": data or {}}}))
    while True:
        message = json.loads(ws.recv())
        if message.get("op") == 7 and message["d"].get("requestId") == request_id:
            if not message["d"]["requestStatus"]["result"]:
                raise RuntimeError("OBS request failed: " + kind)
            return message["d"].get("responseData", {})


scene = request("GetCurrentProgramScene")["currentProgramSceneName"]
frames = []
for index in range(30):
    result = request("GetSourceScreenshot", {
        "sourceName": scene,
        "imageFormat": "png",
        "imageWidth": 960,
        "imageHeight": 540,
        "compressionQuality": -1,
    })
    payload = result["imageData"].split(",", 1)[-1]
    path = OUT / ("frame_%02d.png" % index)
    path.write_bytes(base64.b64decode(payload))
    frames.append(path)
    print("captured", path.name, flush=True)
    time.sleep(1)
ws.close()

baseline = Image.open(frames[0]).convert("RGB")
scores = []
for path in frames:
    image = Image.open(path).convert("RGB")
    stat = ImageStat.Stat(ImageChops.difference(baseline, image))
    scores.append(sum(stat.mean) / 3)
print("change_scores=", ",".join("%.2f" % score for score in scores))

thumb_w, thumb_h, label_h = 320, 180, 22
sheet = Image.new("RGB", (thumb_w * 5, (thumb_h + label_h) * 6), "black")
draw = ImageDraw.Draw(sheet)
for index, path in enumerate(frames):
    image = Image.open(path).convert("RGB").resize((thumb_w, thumb_h))
    x = (index % 5) * thumb_w
    y = (index // 5) * (thumb_h + label_h)
    sheet.paste(image, (x, y + label_h))
    draw.text((x + 5, y + 3), "%02d  %.2f" % (index, scores[index]), fill="white")
sheet_path = OUT / "contact-sheet.png"
sheet.save(sheet_path)
print("CONTACT_SHEET=" + str(sheet_path))
