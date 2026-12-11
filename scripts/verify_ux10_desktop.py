"""Run the ux.10 native regressions on the local interactive Windows desktop."""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from datetime import datetime
from ctypes import wintypes

ROOT = Path(__file__).resolve().parents[1]
VERIFY = ROOT / "artifacts" / "verification"
COMPILER = VERIFY / "offline-compiler"
RUNTIME = COMPILER / "runtime"
HOST = RUNTIME / "dotnet.exe"
STAGE = COMPILER / "ux10-final" / "integration"
TEST = STAGE / "SnapFusion.Tests.Integration.dll"
PACKAGE = VERIFY / "ux10" / "verified-zip"
GROUPS = {
    "desktop": (8, [
        "ComparisonTests.NativePreviewDragMovesTheSplitAndChangesRenderedPixels",
        "ComparisonTests.ComparisonProbeCanRunTwiceInSameDirectory",
        "CaptureFeedbackTests.CopyOnlyRestoresForegroundFromTheEditorAndConfirmationDoesNotActivate",
        "OverlayDragFeedbackTests.NativeDragLeavesSelectedPixelsUncoveredAndRestoresConfirmation",
        "OverlayDragFeedbackTests.InitialLayoutReusePreservesPhysicalBoundsAndRepairsAChangedNativeWindow",
        "InlineCaptureEditingTests.EveryQuickToolHasACompleteMouseTargetBeforeAnyThemeApplicationExists",
        "InlineCaptureEditingTests.PolishToolbarCanMoveWithoutChangingSelectionAndRAdjustsFrozenRange",
    ]),
    "recording": (2, [
        "RecordingWorkerTests.DesktopRegionCapturePreservesEveryFirstFrameWithTheStationaryCursor",
        "RecordingWorkerTests.RegionRecordingCropsTheMonitorToTheSelectedOwnedPixels",
    ]),
}
PREFIX = "SnapFusion.Tests.Integration."
SUMMARY = re.compile(r"Total:\s*(\d+),\s*Errors:\s*(\d+),\s*Failed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Not Run:\s*(\d+)")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="verify files and test discovery without touching the desktop")
    args = parser.parse_args()
    env = dict(os.environ, DOTNET_ROOT=str(RUNTIME), DOTNET_ROOT_X64=str(RUNTIME))
    for rel in ("SnapFusion.dll", "recorder/SnapFusion.Recording.dll", "recorder/SnapFusion.Recording.Worker.dll"):
        digest = lambda p: hashlib.sha256(p.read_bytes()).digest()
        if digest(STAGE / rel) != digest(PACKAGE / rel):
            raise RuntimeError(f"Test host differs from the packaged build: {rel}")
    base = [str(HOST), str(TEST), "-noColor", "-noLogo"]
    listed = subprocess.check_output(base + ["-list", "methods"], env=env, cwd=STAGE).decode("utf-8", "replace").splitlines()
    for _, methods in GROUPS.values():
        for name in methods:
            if PREFIX + name not in listed:
                raise RuntimeError(f"Missing packaged regression: {name}")
    print("ux.10 test binaries and all 9 methods verified.", flush=True)
    if args.check:
        return 0
    evidence = VERIFY / "ux10" / ("interactive-" + datetime.now().strftime("%Y%m%d-%H%M%S-%f"))
    evidence.mkdir()
    print(f"Evidence: {evidence}", flush=True)
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    if not user32.GetCursorPos(ctypes.byref(wintypes.POINT())):
        error = ctypes.get_last_error()
        (evidence / "summary.json").write_text(json.dumps({"status":"blocked","GetCursorPosError":error}), encoding="utf-8")
        print(f"Cannot read the Windows input desktop (Win32 {error}). Run from the unlocked user desktop.")
        return 2
    env["SNAPFUSION_DESKTOP_REGION_EVIDENCE"] = str(evidence / "recording-frames")
    print("Keep the pointer still while recording tests run. Test windows may briefly take focus.", flush=True)
    result = {}
    for group, (expected, methods) in GROUPS.items():
        cmd = base + ["-parallelMode", "none"]
        for name in methods:
            cmd.extend(["-method", PREFIX + name])
        log = evidence / (group + ".log")
        with log.open("wb") as f:
            status = subprocess.run(cmd, env=env, cwd=STAGE, stdout=f, stderr=subprocess.STDOUT).returncode
        matches = SUMMARY.findall(log.read_text(encoding="utf-8", errors="replace"))
        passed = status == 0 and len(matches) == 1 and tuple(map(int, matches[0])) == (expected,0,0,0,0)
        result[group] = {"passed":passed, "exitCode":status, "expectedCases":expected, "runnerCounts":matches, "log":log.name}
        print(group, "PASS" if passed else "CHECK LOG", log, flush=True)
        (evidence / "summary.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    return 0 if all(group["passed"] for group in result.values()) else 1

if __name__ == "__main__":
    sys.exit(main())
