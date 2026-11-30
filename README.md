# MeetScope

**Minutes of every online meeting, made on your own PC. Nothing leaves it.**

MeetScope sits in the Windows system tray. Start it before a meeting and stop it after. You get a PDF with every slide or screen that was shared, each next to what was said while it was on screen. No bot joins the call, nothing is uploaded, and you need no account or API key.

![Sample minutes of meeting](docs/screenshots/sample-report.png)

## Why MeetScope

| | MeetScope | Typical meeting note-takers |
|---|---|---|
| Where your meeting goes | Stays on your PC: audio, screens and transcript | Uploaded to a vendor's cloud |
| Joining the call | Nothing joins; works with any app (Teams, Zoom, Meet, Webex…) | A bot joins as a participant, or one platform only |
| What it keeps of the screen | Only the moments that matter: one image each time shared content changes and settles | A full video recording, or nothing |
| Transcription | Offline Whisper speech-to-text, on your CPU or GPU | Cloud speech-to-text, often limited on free plans |
| Result | A minutes-of-meeting PDF: each screenshot with its discussion | A video link or a wall of text |
| For later AI use | A timeline JSON that links every screenshot, its slide text and transcript lines by time | Locked inside the vendor's app |

## What makes it different

**It captures the shared screen, not the faces.** MeetScope saves an image only when the shared content changes noticeably and then holds still for a moment, so a new slide, a new application screen or the end of a scroll. Webcam tiles, playing videos, mouse movement, pop-up notifications and repeated frames are ignored automatically. A one-hour meeting gives you a few dozen images instead of gigabytes of video.

**It hears both sides.** Your microphone and the PC's speaker output are recorded as separate tracks, so the transcript knows what *you* said and what *others* said. Echo from speakers into the microphone is filtered out.

**It works fully offline.** Speech-to-text runs on your machine with Whisper. With a GPU it picks a larger, more accurate model automatically; on a laptop CPU it uses a fast one. English, Hindi, Bengali, Tamil, Telugu, Marathi, Gujarati, Kannada, Malayalam, Punjabi, Urdu and more, or automatic detection. The text on every screenshot is read with Windows' built-in OCR, also offline.

**It produces minutes, not raw data.** The PDF opens with the meeting name, date, duration and screenshot count, then walks through the meeting screen by screen with time-stamped, speaker-labelled discussion under each one.

**It is ready for AI.** The ZIP next to each PDF holds `meeting.json`, one timeline in which every screenshot (with its OCR text) and every transcript line carries a time and links to the other. Hand it to any AI to get summaries, action items or answers to "what was decided on the pricing slide?", with exact references.

**Build now, or later.** When a meeting ends you choose: build the minutes straight away, or just save the recording in seconds and build it when you have time. Back-to-back meetings never wait for transcription.

**It stays tidy.** Each meeting gets its own dated folder holding exactly two files, for example `2026-11-30_173923\Afternoon_meeting-Mon_30_Nov_2026_14-05.pdf` and `.zip`. The ZIP is sealed by MeetScope. **(Re)Build** turns a saved recording into minutes, or re-transcribes an older one, from either the meeting folder or the ZIP. It refuses ZIPs that MeetScope did not create or that were altered.

## Using it

1. Run `MeetScope.exe`. A notification confirms it started, and its icon appears in the system tray.
2. Right-click the tray icon and choose **Start recording**. The suggested title comes from the date and time; change it if you like, pick where to save, and what to capture.
3. When the meeting ends, choose **Stop recording**, then **Build now** or **Later**. MeetScope works in the background and tells you when the PDF is ready.
4. To build a saved recording later, choose **(Re)Build** and pick the meeting folder or its ZIP.

| Start | Saving | Tray menu |
|---|---|---|
| ![Start dialog](docs/screenshots/start-dialog.png) | ![Saving](docs/screenshots/saving-dialog.png) | ![Tray menu](docs/screenshots/tray-menu.png) |

Notifications tell you what is happening: info for normal events, warnings (for example if the microphone is missing or the captured window was minimised) and errors.

## Requirements

- Windows 10 (version 2004 or later) or Windows 11, 64-bit
- No .NET installation needed
- Optional: any GPU with Vulkan support for faster, more accurate transcription. Place `ggml-medium.bin` in the `models` folder to enable the larger model.

Download the latest version from [Releases](https://github.com/aniruddhaKol/MeetScope/releases/latest).

## Please record responsibly

Recording a meeting may require the consent of everyone taking part. Let participants know when you use MeetScope.

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md). Third-party components keep their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
