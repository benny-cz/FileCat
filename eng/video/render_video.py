#!/usr/bin/env python3
"""Render a FileCat video from a reviewable EDL and the untouched QA captures.

Usage: python eng/video/render_video.py docs/video/edit/video1.json --ffmpeg PATH
The JSON source paths are relative to docs/video. Re-run after replacing a take or
changing in/out points; the script writes a 1080p master, 720p web MP4, poster,
and WebVTT captions. It does not manufacture sound for silent remote captures.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[2]
VIDEO_ROOT = ROOT / "docs" / "video"
FPS = 30


def run(command: list[str]) -> None:
    subprocess.run(command, check=True)


def probe_seconds(ffmpeg: str, path: Path) -> float:
    probe = str(Path(ffmpeg).with_name("ffprobe.exe" if Path(ffmpeg).suffix.lower() == ".exe" else "ffprobe"))
    output = subprocess.check_output(
        [probe, "-v", "error", "-show_entries", "format=duration", "-of",
         "default=noprint_wrappers=1:nokey=1", str(path)], text=True)
    return float(output.strip())


def font(size: int, bold: bool = False) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    names = ["C:/Windows/Fonts/segoeuib.ttf" if bold else "C:/Windows/Fonts/segoeui.ttf",
             "/System/Library/Fonts/Supplemental/Arial Bold.ttf" if bold else "/System/Library/Fonts/Supplemental/Arial.ttf",
             "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf" if bold else "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"]
    for name in names:
        if Path(name).is_file():
            return ImageFont.truetype(name, size)
    return ImageFont.load_default()


def card(path: Path, label: str, series: str) -> None:
    image = Image.new("RGB", (1920, 1080), "#111827")
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 0, 18, 1080), fill="#ed2798")
    draw.rectangle((118, 376, 1802, 382), fill="#374151")
    draw.text((120, 330), "FILECAT", font=font(42, True), fill="#ed2798")
    draw.text((120, 430), label, font=font(95, True), fill="#ffffff")
    draw.text((120, 968), series, font=font(35), fill="#b7c1d0")
    image.save(path)


def timecode(seconds: float) -> str:
    total_ms = round(seconds * 1000)
    hours, remainder = divmod(total_ms, 3600000)
    minutes, remainder = divmod(remainder, 60000)
    secs, millis = divmod(remainder, 1000)
    return f"{hours:02}:{minutes:02}:{secs:02}.{millis:03}"


def write_captions(path: Path, cues: list[tuple[float, float, str]]) -> None:
    lines = ["WEBVTT", ""]
    for index, (start, end, caption) in enumerate(cues, 1):
        lines += [str(index), f"{timecode(start)} --> {timecode(end)}", caption, ""]
    path.write_text("\n".join(lines), encoding="utf-8")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("edl", type=Path)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--keep-work", action="store_true")
    args = parser.parse_args()
    data = json.loads(args.edl.read_text(encoding="utf-8"))
    name = data["id"]
    if not name.startswith("video") or not name[5:].isdigit():
        raise ValueError("id must be video1, video2, or video3")
    shots = data["shots"]
    if not shots:
        raise ValueError("EDL has no shots")
    master_dir = VIDEO_ROOT / "masters"
    export_dir = VIDEO_ROOT / "exports"
    master_dir.mkdir(exist_ok=True)
    export_dir.mkdir(exist_ok=True)
    work_dir = VIDEO_ROOT / ".render-work" / name
    work_dir.mkdir(parents=True, exist_ok=True)
    segment_paths: list[Path] = []
    cues: list[tuple[float, float, str]] = []
    elapsed_frames = 0
    for index, shot in enumerate(shots):
        is_card = "card" in shot
        if is_card == ("source" in shot):
            raise ValueError(f"shot {index} must have exactly one of card or source")
        duration = float(shot.get("duration", 2)) if is_card else float(shot["out"]) - float(shot["in"])
        frames = round(duration * FPS)
        if frames <= 0:
            raise ValueError(f"shot {index} has no frames")
        segment = work_dir / f"{index:03}.mp4"
        if is_card:
            if len(shot["card"].split()) > 5:
                raise ValueError(f"shot {index} title card exceeds five words")
            still = work_dir / f"{index:03}.png"
            card(still, shot["card"], data["title"])
            command = [args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-loop", "1", "-framerate", str(FPS),
                       "-i", str(still), "-frames:v", str(frames)]
        else:
            source = (VIDEO_ROOT / shot["source"]).resolve()
            if not source.is_file() or VIDEO_ROOT.resolve() not in source.parents:
                raise ValueError(f"shot {index} source missing or outside docs/video: {source}")
            command = [args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-ss", str(shot["in"]),
                       "-i", str(source), "-frames:v", str(frames), "-vf",
                       "fps=30,scale=1920:1080:force_original_aspect_ratio=decrease:flags=lanczos,"
                       "pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,"
                       "tpad=stop_mode=clone:stop_duration=60"]
        command += ["-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                    "-r", str(FPS), str(segment)]
        run(command)
        segment_paths.append(segment)
        if shot.get("caption"):
            cues.append((elapsed_frames / FPS, (elapsed_frames + frames) / FPS, shot["caption"]))
        elapsed_frames += frames
    concat_file = work_dir / "concat.txt"
    concat_file.write_text("".join(f"file '{p.as_posix()}'\n" for p in segment_paths), encoding="utf-8")
    master = master_dir / f"{name}.mp4"
    run([args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i",
         str(concat_file), "-c", "copy", "-movflags", "+faststart", str(master)])
    web = export_dir / f"{name}.mp4"
    run([args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-i", str(master), "-vf",
         "scale=1280:720:flags=lanczos", "-an", "-c:v", "libx264", "-preset", "medium", "-crf", "23",
         "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(web)])
    expected = elapsed_frames / FPS
    for path in (master, web):
        actual = probe_seconds(args.ffmpeg, path)
        if abs(actual - expected) > 0.05:
            raise RuntimeError(f"{path} is {actual:.2f}s; edit list calls for {expected:.2f}s")
    poster_at = float(data.get("poster_at", min(4, elapsed_frames / FPS / 2)))
    if not 0 <= poster_at < expected:
        raise ValueError(f"poster_at must be within the {expected:.2f}s edit")
    run([args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-ss", str(poster_at),
         "-i", str(web), "-frames:v", "1", "-q:v", "2", str(export_dir / f"{name}-poster.jpg")])
    write_captions(export_dir / f"{name}.vtt", cues)
    print(f"{name}: {elapsed_frames / FPS:.2f}s, {len(shots)} shots, {master}, {web}")
    if not args.keep_work:
        for path in work_dir.iterdir():
            if path.is_file():
                path.unlink()
        work_dir.rmdir()


if __name__ == "__main__":
    main()
