// The CoPilot driver HUD inside AWSIM, drawn small over the driver's view:
//   left        the conversation with Gustav, a little above the middle: the newest line always at the same place, in
//               a box, larger and amber; older lines above it on a background that fades away upwards, and fading
//               with age themselves
//   top centre  in parking mode: "Parking mode enabled, please refer to the parking GUI" (the web page has the steps)
//   right       the speech prompts, numbered: press the number key (1-9, 0, -, =) or click
//   centre      until Autoware, Gustav and the car pose are all up: a loading panel with each one's state; meanwhile the
//               prompts are hidden and the car's manual inputs (keyboard, G29) are held, so nothing reaches the stack
//               before it can plan (hud.py decides "ready")
//   voice       Gustav's lines, spoken: each text on /vw_copilot/say goes to the voice helper `say` in
//               ~/awsim_assets/tts (or $VW_TTS_DIR): awsim/unity/say.sh + say.py, open source text-to-speech
//               (Orpheus), one process started here once, so the voice changes with no rebuild; setup in
//               awsim/README.md. The newest line replaces one still waiting, a line being spoken is never cut
//               (the helper does that). M mutes / unmutes it.
//   bottom      when the mission is finished (parked, or driven on to the end): a Restart button. It puts the car
//               back where it stood when the stack came up, then publishes /vw_copilot/restart: the stack routes the
//               first mission again and forgets the conversation
// It only draws: the content comes ready-made from vw_maneuver_guide's `hud` node on /vw_copilot/hud (JSON, see
// hud.py), so wording changes need no rebuild. A prompt publishes {"id"} on /vw_copilot/speech_prompt, as the
// driver GUI page did. H hides / shows it. Keys and clicks reach it only while AWSIM's window is focused.
// --first-person on AWSIM's command line: the camera at the driver's eyes (the scene's DriverEye, Kashiwanoha's
// 6_driver_view.cs), instead of following from behind. The lidar's point cloud is not drawn.
//
// Install: awsim/unity/build.sh (copies this file into the AWSIM project's Assets/VwCopilot/ and builds). It adds
// itself to every scene at start (RuntimeInitializeOnLoadMethod): no scene edit.
using System;
using System.Collections.Generic;
using ROS2;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Awsim.Common;

namespace VwCopilot
{
    [Serializable] public class HudPrompt { public string id; public string text; }
    [Serializable] public class HudGroup { public string title; public HudPrompt[] prompts; }
    [Serializable] public class HudLine { public string who; public string text; }
    [Serializable] public class HudItem { public string text; public bool ok; }
    [Serializable] public class HudMsg { public bool ready; public bool finished; public HudItem[] loading; public HudLine[] log; public HudGroup[] groups; public string step; public string detail; }

    public class VwCopilotHud : MonoBehaviour
    {
        const string HudTopic = "/vw_copilot/hud", PromptTopic = "/vw_copilot/speech_prompt", SayTopic = "/vw_copilot/say",
            RestartTopic = "/vw_copilot/restart";
        const int LogLines = 6;
        static readonly Color Panel = new Color(0.05f, 0.07f, 0.10f, 0.55f), ButtonColor = new Color(0.16f, 0.28f, 0.48f, 0.85f),
            Latest = new Color(1f, 0.80f, 0.35f), Older = new Color(0.92f, 0.94f, 1f), Pressed = new Color(0.25f, 0.6f, 0.3f, 0.95f);
        static readonly Key[] Keys = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7,
                                       Key.Digit8, Key.Digit9, Key.Digit0, Key.Minus, Key.Equals };
        static readonly Key[] Numpad = { Key.Numpad1, Key.Numpad2, Key.Numpad3, Key.Numpad4, Key.Numpad5, Key.Numpad6,
                                         Key.Numpad7, Key.Numpad8, Key.Numpad9, Key.Numpad0 };
        static readonly string[] KeyNames = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };

        ISubscription<std_msgs.msg.String> _sub, _subSay;
        IPublisher<std_msgs.msg.String> _pub;
        IPublisher<std_msgs.msg.Empty> _pubRestart;
        Transform _ego; Vector3 _startPosition; Quaternion _startRotation;  // the car, and where a restart puts it
        bool _finished;
        readonly object _lock = new object();
        string _incoming, _shownGroups, _pendingSay;
        static readonly string TtsDir = Environment.GetEnvironmentVariable("VW_TTS_DIR")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/awsim_assets/tts";
        System.Diagnostics.Process _voice;  // the voice helper: Gustav's lines go to its stdin
        bool _hasVoice, _muted;
        float _nextTry;
        Font _font;
        GameObject _root;
        RectTransform _logBox, _stepBox, _promptBox, _promptList, _loadBox, _restartBox;
        Text _step, _detail, _loadLines;
        bool _stackReady;  // hud.py says Autoware, Gustav and the car pose are up
        bool _ready => _stackReady || DebugOverride;
#if UNITY_EDITOR
        // Editor only, never in a built player: drive and press the prompts before the stack is up (tick it on the
        // VwCopilotHud object in Play mode, or press the button on the loading panel)
        [SerializeField] bool _debugOverrideInputs;
        bool DebugOverride => _debugOverrideInputs;
#else
        const bool DebugOverride = false;
#endif
        Array _heldInputs;  // the vehicle's manual inputs, taken out while the stack is not ready
        static readonly System.Reflection.FieldInfo ManualInputs = typeof(Awsim.Entity.AccelVehicleControlModeBasedInputter)
            .GetField("_manuallyInputs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        readonly Text[] _log = new Text[LogLines];
        readonly List<(string id, Image image)> _prompts = new List<(string, Image)>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AddToScene()
        {
            var go = new GameObject("VwCopilotHud");
            DontDestroyOnLoad(go);
            go.AddComponent<VwCopilotHud>();
        }

        void Start()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (FindFirstObjectByType<EventSystem>() == null)  // clicks need one; AWSIM's scenes usually have it
                new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            BuildUi();
            _hasVoice = System.IO.File.Exists(TtsDir + "/say");
            if (!_hasVoice) Debug.LogWarning("VwCopilot: no voice helper " + TtsDir + "/say, Gustav has no voice (awsim/README.md)");
            else StartVoice();  // now, while the loading panel is up: it loads its model once
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--first-person") >= 0) FirstPerson();
            // no lidar points drawn in the view (the sensor still runs and publishes)
            foreach (var v in FindObjectsByType<RGLUnityPlugin.PointCloudVisualization>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                v.enabled = false;
        }

        static void FirstPerson()  // the follow camera, made rigid at the driver's eyes
        {
            var eye = GameObject.Find("DriverEye"); var cam = GameObject.Find("FollowCamera");
            if (eye == null || cam == null) { Debug.LogWarning("VwCopilot: --first-person needs DriverEye and FollowCamera in the scene"); return; }
            if (cam.GetComponent("FollowCamera") is Behaviour follow) follow.enabled = false;
            cam.transform.SetParent(eye.transform, false);
            cam.transform.localPosition = Vector3.zero; cam.transform.localRotation = Quaternion.identity;
            cam.GetComponent<Camera>().nearClipPlane = 0.05f;
        }

        void Update()
        {
            if (_sub == null && Time.unscaledTime >= _nextTry) Connect();
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.hKey.wasPressedThisFrame) _root.SetActive(!_root.activeSelf);
                if (kb.mKey.wasPressedThisFrame) _muted = !_muted;
                for (int i = 0; _ready && i < _prompts.Count && i < Keys.Length; i++)
                    if (kb[Keys[i]].wasPressedThisFrame || (i < Numpad.Length && kb[Numpad[i]].wasPressedThisFrame)) Send(i);
            }
            string data;
            lock (_lock) { data = _incoming; _incoming = null; }
            if (data != null) Show(JsonUtility.FromJson<HudMsg>(data));
            Speak();
            HoldInputs(!_ready);
            _loadBox.gameObject.SetActive(!_ready);
            _promptBox.gameObject.SetActive(_ready && _prompts.Count > 0);
            _restartBox.gameObject.SetActive(_ready && _finished);
        }

        System.Collections.IEnumerator Restart()
        {
            _finished = false;  // the button goes at once; hud.py says when the new run is finished
            yield return new WaitForFixedUpdate();  // between two physics steps, as AWSIM's own teleport
            if (_ego != null)
            {
                _ego.SetPositionAndRotation(_startPosition, _startRotation);
                if (_ego.GetComponent<Rigidbody>() is Rigidbody body)
                {   // the body extrapolates: it must be moved itself, or it puts the transform back
                    body.position = _startPosition; body.rotation = _startRotation;
                    body.linearVelocity = body.angularVelocity = Vector3.zero;
                }
            }
            yield return new WaitForSeconds(1f);  // the stack plans the route from the car's pose: it must see the start first
            _pubRestart?.Publish(new std_msgs.msg.Empty());
        }

        // one helper process for the whole run: starting one per line made the simulation stutter
        void StartVoice()
        {
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo(TtsDir + "/say") { UseShellExecute = false, RedirectStandardInput = true };
                info.Environment["VW_TTS_DIR"] = TtsDir;
                _voice = System.Diagnostics.Process.Start(info);
                _voice.StandardInput.AutoFlush = true;
            }
            catch (Exception e) { Debug.LogWarning("VwCopilot: the voice did not start: " + e.Message); _hasVoice = false; }
        }

        void Speak()
        {
            string text;
            lock (_lock) { text = _pendingSay; _pendingSay = null; }
            if (text == null || !_hasVoice || _muted) return;
            try { _voice.StandardInput.WriteLine(text.Replace('\n', ' ')); }
            catch (Exception e) { Debug.LogWarning("VwCopilot: the voice failed: " + e.Message); _hasVoice = false; }
        }

        // AWSIM's inputter reads every manual input each frame (and a key press switches it to MANUAL): while held it
        // has none, so the car keeps still and its mode stays as the stack sets it
        void HoldInputs(bool hold)
        {
            var inputter = FindFirstObjectByType<Awsim.Entity.AccelVehicleControlModeBasedInputter>();
            if (inputter == null || ManualInputs == null) return;
            var current = ManualInputs.GetValue(inputter) as Array;
            if (hold && current != null && current.Length > 0)
            {
                _heldInputs = current;
                ManualInputs.SetValue(inputter, Array.CreateInstance(current.GetType().GetElementType(), 0));
            }
            else if (!hold && _heldInputs != null)
            {
                ManualInputs.SetValue(inputter, _heldInputs);
                _heldInputs = null;
            }
        }

        void Connect()  // AWSIM's ROS node starts with the scene: retry until it is up
        {
            _nextTry = Time.unscaledTime + 1f;
            try
            {
                var latched = new QualityOfServiceProfile();
                latched.SetDurability(DurabilityPolicy.QOS_POLICY_DURABILITY_TRANSIENT_LOCAL);
                _pub = AwsimRos2Node.CreatePublisher<std_msgs.msg.String>(PromptTopic);
                _pubRestart = AwsimRos2Node.CreatePublisher<std_msgs.msg.Empty>(RestartTopic);
                _subSay = AwsimRos2Node.CreateSubscription<std_msgs.msg.String>(SayTopic, m => { lock (_lock) _pendingSay = m.Data; });
                _sub = AwsimRos2Node.CreateSubscription<std_msgs.msg.String>(HudTopic, m => { lock (_lock) _incoming = m.Data; }, latched);
            }
            catch (Exception) { _sub = null; }
        }

        void Send(int i)
        {
            if (_pub == null || !_ready) return;
            _pub.Publish(new std_msgs.msg.String { Data = "{\"id\": \"" + _prompts[i].id + "\"}" });
            _prompts[i].image.color = Pressed;  // back to normal when the prompts are next drawn or after a moment
            StartCoroutine(Unpress(_prompts[i].image));
        }

        System.Collections.IEnumerator Unpress(Image image)
        {
            yield return new WaitForSecondsRealtime(0.6f);
            if (image != null) image.color = ButtonColor;
        }

        void Show(HudMsg m)
        {
            _stackReady = m.ready;
            _finished = m.finished;
            if (m.ready && _ego == null && FindFirstObjectByType<Awsim.Entity.AccelVehicle>() is Awsim.Entity.AccelVehicle car)
            {   // the inputs were held until now: the car still stands at its start
                _ego = car.transform; _startPosition = _ego.position; _startRotation = _ego.rotation;
            }
            if (!m.ready)
            {
                var lines = new List<string>();
                foreach (var item in m.loading ?? new HudItem[0])
                    lines.Add(item.ok ? "<color=#8be28b>ready</color>     " + item.text : "<color=#9aa4b4>waiting</color>   " + item.text);
                _loadLines.text = string.Join("\n", lines);
            }

            // conversation: newest in the last slot (bottom), older ones above, fading with age
            var log = m.log ?? new HudLine[0];
            for (int slot = 0; slot < LogLines; slot++)
            {
                int age = LogLines - 1 - slot, i = log.Length - 1 - age;
                var t = _log[slot];
                (age == 0 ? t.transform.parent.gameObject : t.gameObject).SetActive(i >= 0);  // the newest has its box
                if (i < 0) continue;
                t.text = (log[i].who == "you" ? "You:  " : "Gustav:  ") + log[i].text;
                t.fontSize = age == 0 ? 19 : 14;
                t.fontStyle = age == 0 ? FontStyle.Bold : FontStyle.Normal;
                var c = age == 0 ? Latest : Older;
                c.a = age == 0 ? 1f : Mathf.Max(0.25f, 0.8f - 0.13f * age);
                t.color = c;
            }
            _logBox.gameObject.SetActive(log.Length > 0);

            _step.text = m.step; _detail.text = m.detail;
            _detail.gameObject.SetActive(!string.IsNullOrEmpty(m.detail));
            _stepBox.gameObject.SetActive(!string.IsNullOrEmpty(m.step));

            var groups = JsonUtility.ToJson(new HudMsg { groups = m.groups });
            if (groups != _shownGroups)  // rebuild the prompts only when they change
            {
                _shownGroups = groups;
                foreach (Transform c in _promptList) Destroy(c.gameObject);
                _prompts.Clear();
                foreach (var g in m.groups ?? new HudGroup[0])
                {
                    Label(_promptList, g.title.ToUpperInvariant(), 11, FontStyle.Bold, new Color(0.7f, 0.76f, 0.86f));
                    foreach (var p in g.prompts ?? new HudPrompt[0]) PromptButton(p);
                }
            }
        }

        void PromptButton(HudPrompt p)
        {
            int n = _prompts.Count;
            var go = new GameObject("Prompt " + p.id, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(_promptList, false);
            var image = go.GetComponent<Image>();
            image.color = ButtonColor;
            go.GetComponent<LayoutElement>().minHeight = 24;
            var t = Label(go.transform, (n < KeyNames.Length ? KeyNames[n] + "   " : "     ") + p.text, 14, FontStyle.Normal, Color.white);
            t.alignment = TextAnchor.MiddleLeft;
            var r = t.rectTransform;
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = new Vector2(8, 2); r.offsetMax = new Vector2(-6, -2);
            go.GetComponent<Button>().onClick.AddListener(() => Send(n));
            _prompts.Add((p.id, image));
        }

        void BuildUi()
        {
            _root = new GameObject("VwCopilotHudCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _root.transform.SetParent(transform, false);
            var canvas = _root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = _root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            // conversation: fixed height, its bottom a little below the middle of the screen, lines stacked from the
            // bottom, so the newest line never moves; the background fades away upwards
            _logBox = Box("Conversation", new Vector2(0, 0.4f), new Vector2(16, 0), 470, false);
            _logBox.pivot = Vector2.zero;
            _logBox.sizeDelta = new Vector2(470, 230);
            var fade = _logBox.GetComponent<Image>();
            fade.sprite = FadeUp(); fade.color = Color.white;
            _logBox.GetComponent<VerticalLayoutGroup>().childAlignment = TextAnchor.LowerLeft;
            for (int i = 0; i < LogLines - 1; i++) _log[i] = Label(_logBox, "", 14, FontStyle.Normal, Older);
            var latest = new GameObject("Latest", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            latest.transform.SetParent(_logBox, false);
            latest.GetComponent<Image>().color = new Color(Panel.r, Panel.g, Panel.b, 0.8f);
            latest.GetComponent<Image>().raycastTarget = false;
            var lv = latest.GetComponent<VerticalLayoutGroup>();
            lv.padding = new RectOffset(10, 10, 6, 6);
            lv.childControlWidth = lv.childControlHeight = true; lv.childForceExpandHeight = false;
            _log[LogLines - 1] = Label(latest.transform, "", 19, FontStyle.Bold, Latest);
            _logBox.gameObject.SetActive(false);

            _stepBox = Box("Step", new Vector2(0.5f, 1), new Vector2(0, -16), 340, true);
            _step = Label(_stepBox, "", 18, FontStyle.Bold, Color.white);
            _detail = Label(_stepBox, "", 15, FontStyle.Normal, new Color(0.6f, 0.9f, 1f));
            _step.alignment = _detail.alignment = TextAnchor.MiddleCenter;
            _stepBox.gameObject.SetActive(false);

            _promptBox = Box("Prompts", new Vector2(1, 0.5f), new Vector2(-16, 0), 330, true);
            _promptBox.GetComponent<VerticalLayoutGroup>().spacing = 4;
            _promptList = _promptBox;
            _promptBox.gameObject.SetActive(false);

            _restartBox = Box("Restart", new Vector2(0.5f, 0), new Vector2(0, 70), 260, true);
            var restart = new GameObject("RestartButton", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            restart.transform.SetParent(_restartBox, false);
            restart.GetComponent<Image>().color = ButtonColor;
            restart.GetComponent<LayoutElement>().minHeight = 34;
            var rt = Label(restart.transform, "Restart from the start", 17, FontStyle.Bold, Color.white);
            rt.alignment = TextAnchor.MiddleCenter;
            rt.rectTransform.anchorMin = Vector2.zero; rt.rectTransform.anchorMax = Vector2.one;
            rt.rectTransform.offsetMin = rt.rectTransform.offsetMax = Vector2.zero;
            restart.GetComponent<Button>().onClick.AddListener(() => StartCoroutine(Restart()));
            _restartBox.gameObject.SetActive(false);

            // loading: shown from the start, until hud.py says the stack is ready
            _loadBox = Box("Loading", new Vector2(0.5f, 0.5f), Vector2.zero, 440, true);
            _loadBox.GetComponent<Image>().color = new Color(Panel.r, Panel.g, Panel.b, 0.85f);
            _loadBox.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(18, 18, 14, 14);
            _loadBox.GetComponent<VerticalLayoutGroup>().spacing = 8;
            Label(_loadBox, "Starting the CoPilot", 22, FontStyle.Bold, Color.white).alignment = TextAnchor.MiddleCenter;
            _loadLines = Label(_loadBox, "<color=#9aa4b4>waiting</color>   the CoPilot", 16, FontStyle.Normal, Older);
            _loadLines.supportRichText = true;
            Label(_loadBox, "The car's controls are held until everything is up.", 13, FontStyle.Italic,
                  new Color(0.7f, 0.76f, 0.86f)).alignment = TextAnchor.MiddleCenter;
#if UNITY_EDITOR
            var debug = new GameObject("DebugOverride", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            debug.transform.SetParent(_loadBox, false);
            debug.GetComponent<Image>().color = new Color(0.55f, 0.25f, 0.1f, 0.9f);
            debug.GetComponent<LayoutElement>().minHeight = 26;
            var dt = Label(debug.transform, "Editor debug: release the controls", 14, FontStyle.Normal, Color.white);
            dt.alignment = TextAnchor.MiddleCenter;
            dt.rectTransform.anchorMin = Vector2.zero; dt.rectTransform.anchorMax = Vector2.one;
            dt.rectTransform.offsetMin = dt.rectTransform.offsetMax = Vector2.zero;
            debug.GetComponent<Button>().onClick.AddListener(() => _debugOverrideInputs = true);
#endif
        }

        static Sprite FadeUp()  // the panel colour, solid at the bottom, gone at the top
        {
            var tex = new Texture2D(1, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < 64; y++)
                tex.SetPixel(0, y, new Color(Panel.r, Panel.g, Panel.b, Panel.a * Mathf.Pow(1f - y / 63f, 1.6f)));
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, 1, 64), new Vector2(0.5f, 0.5f));
        }

        RectTransform Box(string name, Vector2 anchor, Vector2 offset, float width, bool fitHeight)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            go.transform.SetParent(_root.transform, false);
            go.GetComponent<Image>().color = Panel;
            go.GetComponent<Image>().raycastTarget = false;
            var r = (RectTransform)go.transform;
            r.anchorMin = r.anchorMax = r.pivot = anchor;
            r.anchoredPosition = offset;
            r.sizeDelta = new Vector2(width, 0);
            var v = go.GetComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(10, 10, 8, 8);
            v.spacing = 3;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            if (fitHeight) go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return r;
        }

        Text Label(Transform parent, string text, int size, FontStyle style, Color color)
        {
            var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = _font; t.text = text; t.fontSize = size; t.fontStyle = style; t.color = color;
            t.horizontalOverflow = HorizontalWrapMode.Wrap; t.raycastTarget = false;
            return t;
        }

        void OnDestroy()
        {
            if (_sub != null) AwsimRos2Node.RemoveSubscription<std_msgs.msg.String>(_sub);
            if (_subSay != null) AwsimRos2Node.RemoveSubscription<std_msgs.msg.String>(_subSay);
            try { _voice?.StandardInput.Close(); _voice?.Dispose(); } catch (Exception) { }  // stdin closed: the helper ends
            if (_pub != null) AwsimRos2Node.RemovePublisher<std_msgs.msg.String>(_pub);
            if (_pubRestart != null) AwsimRos2Node.RemovePublisher<std_msgs.msg.Empty>(_pubRestart);
        }
    }
}
