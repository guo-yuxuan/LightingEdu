# LightingEdu

LightingEdu is a Unity mixed-reality lighting training project for Meta Quest. It combines scene capture, AI-assisted lighting-plan generation, reference-image rendering, realtime voice tutoring, spatial placement guidance, and training reports.

## Exercise modes

The online workflow supports two exercise modes through `LightingDesignCaptureController`:

- **Target mode** does not require a script. It captures the current scene and generates one focused lighting exercise from the instructor-defined goal and acceptance criteria.
- **Non-target mode** accepts a local `.txt` or `.md` script, analyzes the script together with the captured scene, and generates a multi-step lighting plan.

The default and only build scene is `Assets/Scenes/lightedu.unity`.

## Online features

- Vision analysis of the captured scene
- Lighting-plan generation for target and non-target exercises
- AI reference-image rendering
- OpenAI Realtime voice tutoring
- Photo-based progress checks and spatial placement guidance
- Training report and reinforcement-plan generation

## Credentials

No API key is included in this repository. Both configuration assets keep their `apiKey` field blank and fall back to the `OPENAI_API_KEY` environment variable:

- `Assets/Scripts/LightingDesign/LightingDesignConfig.asset`
- `Assets/Scripts/OpenAIRealtime/RealtimeConfig.asset`

For an Editor session started from PowerShell, set the key only in the current process before launching Unity:

```powershell
$env:OPENAI_API_KEY = "your-api-key"
```

Do not commit a key to either ScriptableObject asset. A long-lived API key embedded in an Android/Quest build can be extracted; production distribution should obtain short-lived credentials from a trusted backend.

## Open and run

1. Install Unity `6000.3.18f1` with Android Build Support.
2. Open the project folder in Unity Hub.
3. Set `OPENAI_API_KEY` in the environment used to launch Unity.
4. Open `Assets/Scenes/lightedu.unity`.
5. Enter Play Mode, or build for Android/Meta Quest.

The Quest build requires the headset-camera permission configured by `Assets/Editor/QuestCameraManifestPatcher.cs`.
