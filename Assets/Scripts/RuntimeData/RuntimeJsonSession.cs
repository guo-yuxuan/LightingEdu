using System;
using System.IO;
using UnityEngine;

namespace RuntimeData
{
    public enum RuntimeJsonRootLocation
    {
        ProjectRootInEditorPersistentDataInBuild,
        PersistentData,
        AbsolutePath,
    }

    /// <summary>
    /// Owns the directory and file names for one Runtime teaching session.
    /// StartNewSession is intentionally called when phase-two teaching begins, so
    /// two lessons in the same application run never share writable JSON files.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RuntimeJsonSession : MonoBehaviour
    {
        [Header("Root Directory")]
        [SerializeField] private RuntimeJsonRootLocation _rootLocation =
            RuntimeJsonRootLocation.ProjectRootInEditorPersistentDataInBuild;
        [Tooltip("Relative to the Unity project root in the Editor, or Application.persistentDataPath in a build.")]
        [SerializeField] private string _rootDirectory = "RuntimeData/Json/Sessions";
        [Tooltip("Used only when Root Location is Absolute Path.")]
        [SerializeField] private string _absoluteRootDirectory = "";

        [Header("Files inside each Session folder")]
        [SerializeField] private string _planFileName = "lighting_plan.json";
        [SerializeField] private string _conversationFileName = "conversation_log.json";
        [SerializeField] private string _teachingRecordsFileName = "lesson_turn_records.json";
        [SerializeField] private string _lessonReportFileName = "lesson_report.txt";
        [SerializeField] private string _stateFileName = "light_state.json";

        [Header("Session Naming")]
        [Tooltip("Optional prefix used before the UTC+8 timestamp.")]
        [SerializeField] private string _sessionPrefix = "lesson";

        public event Action<RuntimeJsonSession> OnSessionStarted;
        /// <summary>
        /// Raised when a previously recorded Session is selected for read/test use.
        /// This is intentionally separate from <see cref="OnSessionStarted"/> so
        /// listeners do not seed or overwrite the existing Session files.
        /// </summary>
        public event Action<RuntimeJsonSession> OnExistingSessionActivated;

        public string SessionId { get; private set; }
        public string SessionDirectory { get; private set; }
        public bool HasActiveSession => !string.IsNullOrEmpty(SessionDirectory);

        public string RootDirectory => ResolveRootDirectory();
        public string PlanPath => ResolveSessionFile(_planFileName, "lighting_plan.json");
        public string ConversationLogPath => ResolveSessionFile(_conversationFileName, "conversation_log.json");
        public string TeachingRecordsPath => ResolveSessionFile(_teachingRecordsFileName, "lesson_turn_records.json");
        public string LessonReportPath => ResolveSessionFile(_lessonReportFileName, "lesson_report.txt");
        public string StatePath => ResolveSessionFile(_stateFileName, "light_state.json");

        /// <summary>Creates a clean directory and makes it the active lesson session.</summary>
        public void StartNewSession()
        {
            string prefix = SanitizeFileName(string.IsNullOrWhiteSpace(_sessionPrefix) ? "lesson" : _sessionPrefix.Trim());
            string timestamp = RuntimeJsonClock.SessionTimestamp();
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
            SessionId = $"{prefix}_{timestamp}_{suffix}";
            SessionDirectory = Path.Combine(ResolveRootDirectory(), SessionId);
            Directory.CreateDirectory(SessionDirectory);
            OnSessionStarted?.Invoke(this);
            Debug.Log($"[RuntimeJson] New teaching session: {SessionDirectory}");
        }

        /// <summary>
        /// Selects an existing Session below <see cref="RootDirectory"/> without
        /// modifying any of its files. Accepts either a Session folder name or its
        /// absolute path. Intended for post-lesson replay and Editor testing.
        /// </summary>
        public bool ActivateExistingSession(string sessionNameOrPath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(sessionNameOrPath))
            {
                error = "Session folder is empty.";
                return false;
            }

            string root;
            string candidate;
            try
            {
                root = Path.GetFullPath(ResolveRootDirectory());
                candidate = Path.IsPathRooted(sessionNameOrPath)
                    ? Path.GetFullPath(sessionNameOrPath.Trim())
                    : Path.GetFullPath(Path.Combine(root, sessionNameOrPath.Trim()));
            }
            catch (Exception e)
            {
                error = $"Invalid Session path: {e.Message}";
                return false;
            }

            string rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                       Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Session must be inside the configured root: {root}";
                return false;
            }

            if (!Directory.Exists(candidate))
            {
                error = $"Session folder does not exist: {candidate}";
                return false;
            }

            string sessionId = new DirectoryInfo(candidate).Name;
            string planPath = Path.Combine(candidate,
                Path.GetFileName(string.IsNullOrWhiteSpace(_planFileName) ? "lighting_plan.json" : _planFileName.Trim()));
            if (!File.Exists(planPath))
            {
                error = $"Session has no lighting plan: {planPath}";
                return false;
            }

            SessionId = sessionId;
            SessionDirectory = candidate;
            OnExistingSessionActivated?.Invoke(this);
            Debug.Log($"[RuntimeJson] Existing teaching session activated: {SessionDirectory}");
            return true;
        }

        private string ResolveRootDirectory()
        {
            if (_rootLocation == RuntimeJsonRootLocation.AbsolutePath &&
                !string.IsNullOrWhiteSpace(_absoluteRootDirectory))
                return Path.GetFullPath(_absoluteRootDirectory.Trim());

            string relative = string.IsNullOrWhiteSpace(_rootDirectory)
                ? Path.Combine("RuntimeData", "Json", "Sessions")
                : _rootDirectory.Trim();

            if (Path.IsPathRooted(relative)) return Path.GetFullPath(relative);

            if (_rootLocation == RuntimeJsonRootLocation.PersistentData)
                return Path.GetFullPath(Path.Combine(Application.persistentDataPath, relative));

#if UNITY_EDITOR
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.GetFullPath(Path.Combine(projectRoot, relative));
#else
            return Path.GetFullPath(Path.Combine(Application.persistentDataPath, relative));
#endif
        }

        private string ResolveSessionFile(string configuredName, string fallbackName)
        {
            if (!HasActiveSession) return null;
            string fileName = string.IsNullOrWhiteSpace(configuredName) ? fallbackName : configuredName.Trim();
            return Path.Combine(SessionDirectory, Path.GetFileName(fileName));
        }

        private static string SanitizeFileName(string value)
        {
            foreach (char invalid in Path.GetInvalidFileNameChars())
                value = value.Replace(invalid, '_');
            return string.IsNullOrWhiteSpace(value) ? "lesson" : value;
        }
    }
}
