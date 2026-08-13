# AirBoost

**AirPods (and other Bluetooth headphones) are too quiet on Windows 10 / 11, even at 100%.**
AirBoost fixes the cause, then gives you a real amplifier for the cases where the fix is not enough.

Download the installer from [Releases](https://github.com/borenw/airboost/releases). Windows 10 or 11, x64 or ARM64.

---

## Why this happens

It is not your imagination and it is not the AirPods — the same AirPods are much louder on a phone or a Mac.
Two things in the Windows Bluetooth stack cause it.

**1. Absolute volume.** Windows maps its own master slider onto the headset's AVRCP *absolute volume*
scale and sends that number over the air. The top of that mapped scale lands well short of what the
AirPods will actually do, so "100%" in Windows is nowhere near 100% in your ears. Turning absolute
volume off makes Windows send full-scale audio and leaves the AirPods at their own level — for most
people this alone is the whole fix, and it is a large jump, not a nudge.

**2. The hands-free profile.** The moment anything opens the AirPods microphone — Teams, Discord, a
web page that asked for mic permission, even a browser tab that is merely *holding* it — Windows drops
the link from stereo A2DP to HFP. That profile is mono, band-limited to 8–16 kHz, and much quieter.
People usually describe this as "it randomly goes quiet and sounds like a phone call."

---

## What AirBoost does

The window is three steps, in the order worth trying them.

### Step 1 · Windows Bluetooth fixes  (administrator, once)

- **Turn off Bluetooth absolute volume** — writes `DisableAbsoluteVolume = 1` under
  `HKLM\SYSTEM\CurrentControlSet\Services\BTHENUM\Parameters`.
- **Disable the "Hands-Free AG Audio" endpoint** — stops the drop to HFP by removing the endpoint
  Windows would switch to.
- **Restart the Bluetooth and audio services** so both take effect without a reboot.

**Undo fixes** puts all of it back. AirBoost elevates only for the moment it writes these values; the
rest of the app runs as a normal user.

After applying, disconnect and reconnect the AirPods.

### Step 2 · Stop anything from throwing away headroom

The master slider reading 100 does not mean everything is at 100. A browser left at 30% in the volume
mixer, or a game with its own session volume low, looks exactly like "Windows is quiet." Step 2 pins
the endpoint master volume, its mute flag, and every per-app session volume at 100% and keeps them
there while AirBoost runs.

### Step 3 · Extra boost — a real amplifier

If the AirPods are still not loud enough (a quiet podcast, a badly mastered recording), this adds up to
**+24 dB** of digital gain with a peak limiter in front of the output.

The limiter is the part that matters. Adding gain without one just squares off every waveform peak,
which is why cheap volume boosters sound like a blown speaker. AirBoost uses a feed-forward peak
limiter (1.5 ms attack, 180 ms release, −1 dBFS ceiling) plus soft saturation for the few samples the
envelope follower cannot catch, so the extra gain arrives as loudness rather than distortion.

**How the routing works.** AirBoost captures everything Windows mixes for one device, amplifies it,
and plays the result into another. Those must be two different devices — capturing a device and
playing back into that same device is a feedback loop, and AirBoost refuses to start it.

So you need somewhere for Windows to play into that you do not listen to:

- **Best: a virtual audio cable.** Install [VB-CABLE](https://vb-audio.com/Cable/) (free, donationware).
  Make **CABLE Input** the Windows default output device, and in AirBoost set
  *Windows plays into* = `CABLE Output`, *You listen on* = your AirPods. Nothing physical plays the
  audio, so nothing leaks. AirBoost detects a cable automatically and picks it.
- **No install: use your laptop speakers as the tap.** Make **Speakers** the Windows default output
  and drag their volume to **0**, then set *Windows plays into* = `Speakers`,
  *You listen on* = your AirPods. WASAPI loopback capture happens before the endpoint volume control,
  so AirBoost still receives full-amplitude audio while the speakers stay silent. This works on most
  machines but depends on the audio driver — if you hear nothing, the driver is zeroing the loopback
  stream and you need the virtual cable instead.

Step 3 costs latency — around 90 ms by default, adjustable from 30 to 400 ms. That is fine for music
and podcasts, noticeable on video, and too much for games. Lower the latency until it stutters, then
back off. Bluetooth already adds 150–200 ms of its own, so video was already going to be behind.

### Also in the app

- Live output meter with limiter gain-reduction readout.
- Tray icon: boost on/off, ±1 dB, max out volumes, exit. Closing the window keeps it running.
- Global hotkeys: `Ctrl+Alt+↑` / `Ctrl+Alt+↓` change the boost, `Ctrl+Alt+B` toggles it.
- Start with Windows, optionally minimised.

---

## Install

Grab `AirBoost-<version>-Setup-x64.exe` from [Releases](https://github.com/borenw/airboost/releases)
and run it, or take a `portable` zip and unzip it anywhere — it is self-contained and needs no .NET
runtime installed.

The binaries are not code-signed, so on first run SmartScreen shows *"Windows protected your PC"*.
**More info → Run anyway.**

## Uninstall

Uninstall from Settings → Apps as usual. If you applied step 1, click **Undo fixes** first — the
uninstaller removes AirBoost but does not revert Windows settings for you.

---

## Troubleshooting

| Symptom | What to do |
| --- | --- |
| Applying fixes says Windows refused to change an endpoint | The `MMDevices` registry keys are locked down on some builds. Open the Sound Control Panel (button in the app) → Playback → right-click *Hands-Free AG Audio* → Disable. |
| Still quiet after step 1 | Disconnect and reconnect the AirPods, or reboot. The registry value is only read when the Bluetooth stack sets up the link. |
| Audio goes mono and muffled during calls | The hands-free profile took over. That is what step 1's second checkbox prevents. |
| "Start boost" is greyed out | The two device rows are set to the same device. Pick a different one for *Windows plays into*. |
| Boost runs but there is no sound | You picked a source device Windows is not actually playing into. Make that device the Windows default output. |
| Crackling or stuttering | Raise the latency in step 3. |
| It got loud but harsh | Turn the boost down. Above roughly +15 dB the limiter is working hard on most material, and no limiter is free. |

---

## Building from source

Needs the .NET 8 SDK. The Windows Desktop targeting pack comes down as a NuGet package, so the
project restores and builds from macOS and Linux too (`EnableWindowsTargeting`) — but the installer
step only runs on Windows.

```
dotnet publish src/AirBoost/AirBoost.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -o publish/win-x64
```

The installer is [Inno Setup](https://jrsoftware.org/isinfo.php):

```
ISCC.exe /DAppVersion=1.0.0 /DSourceDir=..\publish\win-x64 installer\AirBoost.iss
```

Pushing a `v*` tag builds both architectures, packages the installer, and publishes a GitHub release
(`.github/workflows/build.yml`).

### Layout

| File | What it holds |
| --- | --- |
| `BluetoothFixes.cs` | The registry work and the elevation hand-off (a JSON job file passed to an elevated copy of the exe) |
| `AudioDevices.cs` | Endpoint enumeration, AirPods / hands-free / virtual-cable detection |
| `VolumeMaximizer.cs` | The 100% watchdog — endpoint master, mute, per-channel and per-app session volumes |
| `BoostEngine.cs` | WASAPI loopback capture → resample → channel map → gain + limiter → WASAPI render, with clock-drift trimming |
| `Dsp/GainLimiterSampleProvider.cs` | The gain stage and peak limiter |
| `MainForm.cs` | The window, tray icon and hotkeys |

## Licence

MIT — see [LICENSE](LICENSE). Uses [NAudio](https://github.com/naudio/NAudio) (MIT).

Not affiliated with Apple. "AirPods" is a trademark of Apple Inc., used here only to describe what the
tool is for.
