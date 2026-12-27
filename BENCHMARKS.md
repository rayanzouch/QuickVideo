# Measuring QuickVideo

## Synthetic preview run

Windows 11 x64, GeForce RTX 3060 Ti, eight logical CPU threads. Each trial alternated between two generated Direct3D textures at 2560 × 1440 for 12 seconds. Native Windows encoding produced H.264 at 1920 × 1080 with sound disabled.

| Target | Source / decoded frames | Repeated markers | Worker CPU share | Peak worker RAM | First sample |
| --- | ---: | ---: | ---: | ---: | ---: |
| 30 fps | 360 / 360 | 0 | 1.30% | 160.3 MiB | 1,895 ms |
| 60 fps | 720 / 720 | 0 | 1.94% | 154.0 MiB | 713 ms |

One run per setting, 30 fps first. Startup includes process launch, texture generation, media initialization and the first submitted sample. Caches and power state can change startup time. The 60 fps trial used 1,984 ms of process CPU time over 12,812 ms of wall time across eight logical processors. Peak working set includes the synthetic source. CPU share excludes the tray, other processes, desktop compositor, GPU work and decode validation. Video memory is separate.

The five-second idle harness measured 35.3 MiB working set and no CPU time at the process counter’s resolution. It runs the tray message loop with the shell icon and hotkey registration disabled. This is a short test, not a guarantee of zero CPU usage.

The synthetic source tests GPU texture copies, scheduling, scaling, file encoding and disposal. It does not open a real display, microphone or speaker. It cannot measure FPS impact in a game or predict power use on another computer. Real Windows screen access was unavailable in the test environment. macOS remains untested.

## Reproduce

From the repository root on Windows, install a full FFmpeg 8 build including ffprobe for file analysis. Then run the commands below. The native recorder itself has no FFmpeg requirement.

```powershell
.\windows\build.ps1 -Tests
.\windows\build.ps1 -Tests -Bench
.\windows\build.ps1 -Tests -Ffmpeg
.\windows\build.ps1 -Tests -Nvenc
```

The last command needs a compatible NVIDIA encoder. The first suite tests default settings, shortcut validation, state transitions, aspect ratios, cancellation, all four audio combinations and manual stop. It uses synthesized tones and verifies H.264, optional AAC, file finalization and track durations with ffprobe. The benchmark checks source throughput and decodes each file. A patch in the upper left alternates brightness, so repeated frames show up even when the file reports a perfect frame count. A source rate below 98% of target or over 2% repeated markers fails the benchmark. Generated files stay in the ignored build directory.

On macOS, compile the policy tests and the application locally.

```sh
mkdir -p build
xcrun swiftc -swift-version 5 macos/Policy.swift tests/Mac.swift -o build/Checks
build/Checks
bash macos/build.sh
```

## Validation before release

1. Test on a Windows desktop with an NVIDIA card, an AMD PC, an Intel integrated GPU laptop, an Apple silicon Mac and an Intel Mac that supports macOS 15. Record OS, GPU and driver versions.
2. On each machine, verify the first-run permission flow, denial, shortcut conflicts, rapid start/stop, quit during recording, output path with spaces, a disconnected audio device and an unwritable destination.
3. Record a static desktop, a scrolling webpage and a fast game. Check cursor visibility, aspect ratio and sound. Use a visible clap with a matching audio pulse at the start and end of a ten-minute clip to measure sync and drift.
4. For a repeatable game benchmark, run the same scene three times each with QuickVideo closed, idle, recording at 30 fps and recording at 60 fps. Keep the resolution, power mode and FPS cap constant. Compare median average FPS, 1% lows, frame times, CPU, GPU engines, working set and video memory.
5. Check that the encoder exits and capture indicators clear after stopping. Confirm that no screen data or audio is generated before the first shortcut. Keep each platform’s results separate.
