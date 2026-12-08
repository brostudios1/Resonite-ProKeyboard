using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;
using Renderite.Shared;
using ResoniteModLoader;

namespace ProKeyboardMod;

public sealed class ProKeyboardMod : ResoniteMod
{
    public override string Name => "ProKeyboardMod";
    public override string Author => "ProKeyboard";
    public override string Version => "0.1.0-beta.1";
    public override string Link => "https://github.com/brostudios1/Resonite-ProKeyboard";

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyEnabled =
        new("Enabled", "Enable enhanced 20k geometric swipe & offline Whisper voice input", () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyDirectSwipe =
        new("DirectTypeOnSwipeRelease", "Type swiped words directly into the focused text field on release", () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyDirectVoice =
        new("DirectTypeOnVoice", "Type offline Whisper speech transcriptions directly into the focused text field", () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyPersonalLearning =
        new("EnablePersonalLearning", "Learn new words and word-pair bigrams automatically", () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<string> KeyWhisperModel =
        new("WhisperModel", "Offline Whisper model (tiny.en, base.en, or small.en)", () => "tiny.en");

    internal static ModConfiguration? Config;
    internal static GeometricSwipeEngine? Engine20k;
    internal static PersonalDictionary? UserDict;
    internal static ProKeyboardMod? Instance;

    private static readonly ConditionalWeakTable<VirtualKeyboard, KeyboardController> Controllers = new();

    public override void OnEngineInit()
    {
        Instance = this;
        Config = GetConfiguration();
        Config?.Save(true);

        string modDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        string rmlRoot = Directory.GetParent(modDir)?.FullName ?? AppContext.BaseDirectory;
        string cfgDir = Path.Combine(rmlRoot, "rml_config", "ProKeyboard");

        UserDict = new PersonalDictionary(Path.Combine(cfgDir, "user_dict.json"));
        Engine20k = new GeometricSwipeEngine();
        Msg($"Loaded GeometricSwipeEngine ({Engine20k.WordCount} words) and PersonalDictionary ({cfgDir})");

        var harmony = new Harmony("com.prokeyboard.mod");
        harmony.PatchAll(typeof(ProKeyboardMod).Assembly);
    }

    internal static string GetModelsDir()
    {
        string modDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        string rmlRoot = Directory.GetParent(modDir)?.FullName ?? AppContext.BaseDirectory;
        return Path.Combine(rmlRoot, "rml_config", "ProKeyboard", "models");
    }

    [HarmonyPatch(typeof(VirtualKeyboard), "OnCommonUpdate")]
    private static class PatchVirtualKeyboardUpdate
    {
        private static void Postfix(VirtualKeyboard __instance)
        {
            if (Config?.GetValue(KeyEnabled) == false) return;
            if (__instance == null || __instance.IsRemoved || __instance.IsDestroyed) return;

            if (!Controllers.TryGetValue(__instance, out var ctrl))
            {
                var dynSpace = __instance.Slot.GetComponent<DynamicVariableSpace>(
                    d => string.Equals(d.SpaceName.Value, "ProKeyboard", StringComparison.Ordinal));
                if (dynSpace == null) return;

                ctrl = new KeyboardController(__instance, dynSpace);
                Controllers.Add(__instance, ctrl);
                ctrl.Attach();
            }

            ctrl.Tick();
        }
    }

    private sealed class KeyboardController
    {
        private readonly VirtualKeyboard _vk;
        private readonly DynamicVariableSpace _space;
        private readonly OfflineWhisperStt _stt;
        private readonly List<Vec2> _stroke = new(128);
        private readonly Stopwatch _dragRefreshSw = new();
        private readonly Stopwatch _bkspSw = new();

        private DynamicValueVariable<bool>? _dvModActive;
        private DynamicValueVariable<bool>? _dvVoiceListening;
        private Slot? _canvasSlot;
        private Sync<string>? _stStatus;
        private Sync<string>? _stBestSwipe;
        private Sync<string>? _stSwipedSentence;
        private Sync<string>? _stVoiceIns;
        private Sync<string>? _stVoiceLbl;
        private Sync<bool>? _stSwipeMode;
        private readonly Sync<string>?[] _stChipLbl = new Sync<string>?[4];
        private readonly Sync<string>?[] _stChipIns = new Sync<string>?[4];
        private readonly string[] _currentChipWords = new string[4];

        private string _tapBuffer = string.Empty;
        private string _prevWord = string.Empty;
        private string _lastCommittedText = string.Empty;
        private string _lastObservedText = string.Empty;
        private int _lastObservedCaret = -2;
        private int _lastCommittedChars;
        private bool _lastCommitMod;
        private bool _attached;

        public KeyboardController(VirtualKeyboard vk, DynamicVariableSpace space)
        {
            _vk = vk;
            _space = space;
            _stt = new OfflineWhisperStt(
                GetModelsDir(),
                status => RunOnWorld(() => SetStatus(status)),
                phrase => RunOnWorld(() => OnVoicePhrase(phrase)));
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;

            foreach (var dv in _vk.Slot.GetComponents<DynamicValueVariable<bool>>())
            {
                if (dv.VariableName.Value == "ModActive") _dvModActive = dv;
                else if (dv.VariableName.Value == "VoiceListening") _dvVoiceListening = dv;
            }
            if (_dvModActive != null) _dvModActive.Value.Value = true;
            if (_dvVoiceListening != null) _dvVoiceListening.Value.Value = false;

            _canvasSlot = _vk.Slot.FindChild("CanvasSlot", false, false, 2);
            UpgradeKeyboardLayout();
            var pfRoot = _vk.Slot.FindChild("PF_SmartEngine", false, false, 2);
            if (pfRoot != null)
            {
                _stStatus = FindStoreField<string>(pfRoot, "Store_StatusDisplay");
                _stBestSwipe = FindStoreField<string>(pfRoot, "Store_BestSwipeInsert");
                _stSwipedSentence = FindStoreField<string>(pfRoot, "Store_SwipedSentence");
                _stVoiceIns = FindStoreField<string>(pfRoot, "Store_VoiceInsertText");
                _stVoiceLbl = FindStoreField<string>(pfRoot, "Store_VoiceButtonLabel");
                _stSwipeMode = FindStoreField<bool>(pfRoot, "Store_SwipeMode");
                for (int i = 0; i < 4; i++)
                {
                    _stChipLbl[i] = FindStoreField<string>(pfRoot, $"Store_ChipLabel_{i}");
                    _stChipIns[i] = FindStoreField<string>(pfRoot, $"Store_ChipInsert_{i}");
                    if (_stChipIns[i] != null) _stChipIns[i]!.Value = string.Empty;
                }
            }

            var overlayBtn = _canvasSlot?.FindChild("SwipeOverlay", false, false, 2)?.GetComponent<Button>();
            if (overlayBtn != null)
            {
                overlayBtn.LocalPressed += OnSwipePressed;
                overlayBtn.LocalPressing += OnSwipePressing;
                overlayBtn.LocalReleased += OnSwipeReleased;
            }

            var voiceBtn = FindKeyButton("Btn_VoiceConnect");
            if (voiceBtn != null) voiceBtn.LocalPressed += OnVoiceTogglePressed;

            var voiceInsBtn = FindKeyButton("Btn_VoiceInsert");
            if (voiceInsBtn != null) voiceInsBtn.LocalPressed += OnVoiceInsertPressed;

            var clearBtn = FindKeyButton("Btn_ClearTrail");
            if (clearBtn != null) clearBtn.LocalPressed += OnClearPressed;

            var sendBtn = FindKeyButton("Btn_SendSwiped");
            if (sendBtn != null)
            {
                sendBtn.LocalPressed += OnSendPressed;
                sendBtn.LocalReleased += OnSendReleased;
            }

            var bkspBtn = FindKeyButton("Key_Backspace");
            if (bkspBtn != null) bkspBtn.LocalPressed += OnBackspacePressed;

            var capsBtn = FindKeyButton("Key_Caps");
            if (capsBtn != null) capsBtn.LocalPressed += OnCapsPressed;

            foreach (var endName in new[] { "Key_Space", "Key_Enter", "Key_Period", "Key_Comma", "Num_3_Ent" })
            {
                var eb = FindKeyButton(endName);
                if (eb != null) eb.LocalPressed += (_, _) => CommitTapWordOnBoundary(endName);
            }

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var cb = FindKeyButton($"Chip_{idx}");
                if (cb != null) cb.LocalPressed += (_, _) => OnChipPressed(idx);
            }

            for (char ch = 'A'; ch <= 'Z'; ch++)
            {
                char lc = char.ToLowerInvariant(ch);
                var lb = FindKeyButton($"Key_{ch}");
                if (lb != null) lb.LocalPressed += (_, _) => OnLetterTapped(lc);
            }

            SetStatus("ProKeyboardMod Active (20k Swipe + Offline Whisper)");
        }

        public void Tick()
        {
            if (_vk.IsRemoved || _vk.IsDestroyed)
            {
                _stt.Dispose();
                return;
            }
            if (_dvModActive != null && !_dvModActive.Value.Value)
                _dvModActive.Value.Value = true;
            if (_dvVoiceListening != null && _dvVoiceListening.Value.Value != _stt.IsListening)
                _dvVoiceListening.Value.Value = _stt.IsListening;

            SyncWithTargetText();
        }

        private void OnSwipePressed(IButton btn, ButtonEventData data)
        {
            if (_canvasSlot == null || Engine20k == null) return;
            float3 local = _canvasSlot.GlobalPointToLocal(data.globalPoint);
            _stroke.Clear();
            _stroke.Add(new Vec2(local.x, local.y));
            _dragRefreshSw.Restart();
            char ch = GeometricSwipeEngine.DecodeClosestKey(GeometricSwipeEngine.CanvasLocalToNormalized(local.x, local.y));
            SetStatus($"Swipe: {ch}");
        }

        private void OnSwipePressing(IButton btn, ButtonEventData data)
        {
            if (_canvasSlot == null || Engine20k == null) return;
            float3 local = _canvasSlot.GlobalPointToLocal(data.globalPoint);
            var pt = new Vec2(local.x, local.y);
            if (_stroke.Count == 0 || pt.Dist(_stroke[^1]) >= 6.0f)
                _stroke.Add(pt);

            if (_dragRefreshSw.ElapsedMilliseconds >= 55 && _stroke.Count >= 2)
            {
                _dragRefreshSw.Restart();
                var cands = Engine20k.MatchSwipeCanvas(_stroke, _prevWord, UserDict, 4);
                UpdateSwipePreviewChips(cands);
            }
        }

        private void OnSwipeReleased(IButton btn, ButtonEventData data)
        {
            if (_canvasSlot == null || Engine20k == null) return;
            float3 local = _canvasSlot.GlobalPointToLocal(data.globalPoint);
            _stroke.Add(new Vec2(local.x, local.y));

            var cands = Engine20k.MatchSwipeCanvas(_stroke, _prevWord, UserDict, 4);
            UpdateSwipePreviewChips(cands);
            if (cands.Count == 0) return;

            string best = cands[0].Word;
            string ins = best + " ";
            bool direct = Config?.GetValue(KeyDirectSwipe) ?? true;
            if (direct)
            {
                _vk.InputInterface.TypeAppend(ins, _vk.World);
                _lastCommittedChars = ins.Length;
                _lastCommittedText = ins;
                _lastCommitMod = true;
            }
            else if (_stSwipedSentence != null)
            {
                _stSwipedSentence.Value += ins;
            }
            if (_stBestSwipe != null)
                _stBestSwipe.Value = ins;

            if (Config?.GetValue(KeyPersonalLearning) ?? true)
                UserDict?.LearnWord(best, _prevWord);
            _prevWord = best;
            _stroke.Clear();
            SetStatus($"Swiped: {best}");
        }

        private void OnLetterTapped(char ch)
        {
            if (_stSwipeMode?.Value == true) return;
            _lastCommittedChars = 0;
            _lastCommittedText = string.Empty;
            _lastCommitMod = false;
            _tapBuffer += ch;
            RefreshTapChips();
        }

        private void OnCapsPressed(IButton btn, ButtonEventData data)
        {
            bool next = !(_vk.HoldShift.Value && _vk.ShiftActive.Value);
            _vk.HoldShift.Value = next;
            _vk.ShiftActive.Value = next;
        }

        private void CommitTapWordOnBoundary(string keyName)
        {
            if (_stSwipeMode?.Value == true) return;
            if (!string.IsNullOrEmpty(_tapBuffer))
            {
                bool learnBoundary = keyName is "Key_Space" or "Key_Enter" or "Key_Period" or "Key_Comma" or "Num_3_Ent";
                if (learnBoundary && _tapBuffer.Length >= 2 && (Config?.GetValue(KeyPersonalLearning) ?? true))
                    UserDict?.LearnWord(_tapBuffer, _prevWord);
                _prevWord = _tapBuffer;
                _tapBuffer = string.Empty;
                ResetDefaultChips();
                SetStatus("Ready - Tap Mode");
            }
        }

        private void OnBackspacePressed(IButton btn, ButtonEventData data)
        {
            bool swipe = _stSwipeMode?.Value == true;
            if (swipe)
            {
                bool dbl = _bkspSw.IsRunning && _bkspSw.ElapsedMilliseconds <= 850;
                _bkspSw.Restart();
                if (dbl && _lastCommitMod && _lastCommittedChars > 1)
                {
                    int extra = ComputeExtraBackspaceCountForDoubleTap();
                    SendBackspaces(extra);
                    _lastCommittedChars = 0;
                    _lastCommittedText = string.Empty;
                    _lastCommitMod = false;
                    SetStatus("Deleted last word - Swipe ON");
                }
            }
            else if (_vk.TargetText == null && _tapBuffer.Length > 0)
            {
                _tapBuffer = _tapBuffer[..^1];
                if (_tapBuffer.Length > 0) RefreshTapChips();
                else
                {
                    ResetDefaultChips();
                    SetStatus("Ready - Tap Mode");
                }
            }
        }

        private void OnChipPressed(int idx)
        {
            if (idx < 0 || idx >= 4) return;
            string word = _currentChipWords[idx];
            if (string.IsNullOrEmpty(word)) return;

            bool swipe = _stSwipeMode?.Value == true;
            if (swipe && _lastCommitMod)
            {
                int delLen = ComputeBackspaceCountForLastCommit();
                string ins = word + " ";
                _vk.InputInterface.TypeAppend((delLen > 0 ? new string('\b', delLen) : string.Empty) + ins, _vk.World);
                _lastCommittedChars = ins.Length;
                _lastCommittedText = ins;
                _lastCommitMod = true;
                if (Config?.GetValue(KeyPersonalLearning) ?? true)
                    UserDict?.LearnWord(word, _prevWord);
                _prevWord = word;
                SetStatus($"Picked: {word}");
            }
            else
            {
                string ins = word + " ";
                if (!string.IsNullOrEmpty(_tapBuffer) && word.StartsWith(_tapBuffer, StringComparison.Ordinal))
                {
                    string suffix = word[_tapBuffer.Length..];
                    _vk.InputInterface.TypeAppend(suffix + " ", _vk.World);
                }
                else
                {
                    string back = _tapBuffer.Length > 0 ? new string('\b', _tapBuffer.Length) : string.Empty;
                    _vk.InputInterface.TypeAppend(back + ins, _vk.World);
                }
                _lastCommittedChars = ins.Length;
                _lastCommittedText = ins;
                _lastCommitMod = swipe;
                if (Config?.GetValue(KeyPersonalLearning) ?? true)
                    UserDict?.LearnWord(word, _prevWord);
                _prevWord = word;
                _tapBuffer = string.Empty;
                if (!swipe) ResetDefaultChips();
                SetStatus($"Inserted: {word}");
            }
        }

        private void OnClearPressed(IButton btn, ButtonEventData data)
        {
            _stroke.Clear();
            _tapBuffer = string.Empty;
            _lastCommittedChars = 0;
            _lastCommittedText = string.Empty;
            _lastCommitMod = false;
            if (_stSwipedSentence != null) _stSwipedSentence.Value = string.Empty;
            if (_stBestSwipe != null) _stBestSwipe.Value = string.Empty;
            ResetDefaultChips();
            SetStatus(_stSwipeMode?.Value == true ? "Cleared - Swipe ON" : "Ready - Tap Mode");
        }

        private void OnSendPressed(IButton btn, ButtonEventData data)
        {
            if (_stSwipedSentence == null || string.IsNullOrEmpty(_stSwipedSentence.Value))
                _vk.InputInterface.TypeAppend("\n", _vk.World);
        }

        private void OnSendReleased(IButton btn, ButtonEventData data)
        {
            if (_stSwipedSentence != null && !string.IsNullOrEmpty(_stSwipedSentence.Value))
                _stSwipedSentence.Value = string.Empty;
            SetStatus("Sent");
        }

        private void OnVoiceTogglePressed(IButton btn, ButtonEventData data)
        {
            if (_stt.IsListening)
            {
                _stt.StopListening();
                if (_dvVoiceListening != null) _dvVoiceListening.Value.Value = false;
                SetStatus("Voice OFF");
            }
            else
            {
                string model = Config?.GetValue(KeyWhisperModel) ?? "tiny.en";
                _ = _stt.StartListeningAsync(_vk.Engine.AudioSystem, model).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully)
                        RunOnWorld(() => { if (_dvVoiceListening != null) _dvVoiceListening.Value.Value = t.Result; });
                });
            }
        }

        private void OnVoiceInsertPressed(IButton btn, ButtonEventData data)
        {
            if (_stVoiceIns != null && !string.IsNullOrEmpty(_stVoiceIns.Value))
            {
                _vk.InputInterface.TypeAppend(_stVoiceIns.Value, _vk.World);
                _stVoiceIns.Value = string.Empty;
            }
            if (_stVoiceLbl != null) _stVoiceLbl.Value = "No speech yet";
        }

        private void OnVoicePhrase(string phrase)
        {
            if (string.IsNullOrWhiteSpace(phrase)) return;
            string ins = phrase.Trim() + " ";
            if (Config?.GetValue(KeyDirectVoice) ?? true)
            {
                _vk.InputInterface.TypeAppend(ins, _vk.World);
                _lastCommittedChars = ins.Length;
                _lastCommittedText = ins;
                _lastCommitMod = true;
                if (_stVoiceIns != null) _stVoiceIns.Value = string.Empty;
                if (_stVoiceLbl != null) _stVoiceLbl.Value = $"Dictated: {phrase}";
            }
            else
            {
                if (_stVoiceIns != null) _stVoiceIns.Value = ins;
                if (_stVoiceLbl != null) _stVoiceLbl.Value = $"Voice: {ins}";
            }

            if (Config?.GetValue(KeyPersonalLearning) ?? true)
            {
                foreach (string w in phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    UserDict?.LearnWord(w, _prevWord);
                    string sw = PersonalDictionary.SanitizeWord(w);
                    if (sw.Length >= 2) _prevWord = sw;
                }
            }
            SetStatus($"Voice: {phrase}");
        }

        private void SendBackspaces(int count)
        {
            if (count > 0)
                _vk.InputInterface.TypeAppend(new string('\b', count), _vk.World);
        }

        private bool TryGetEditableTargetText(out string text, out int caret)
        {
            var tgt = _vk.TargetText;
            if (tgt == null || tgt.IsDestroyed || tgt.IsRemoved || !string.IsNullOrEmpty(tgt.MaskPattern))
            {
                text = string.Empty;
                caret = 0;
                return false;
            }
            text = tgt.Text ?? string.Empty;
            int raw = tgt.CaretPosition;
            caret = (raw < 0 || raw > text.Length) ? text.Length : raw;
            return true;
        }

        private int ComputeBackspaceCountForLastCommit()
        {
            if (!TryGetEditableTargetText(out string curText, out int caret))
                return _lastCommittedChars;

            string beforeCaret = curText[..caret];
            if (!string.IsNullOrEmpty(_lastCommittedText))
            {
                if (beforeCaret.EndsWith(_lastCommittedText, StringComparison.Ordinal))
                    return _lastCommittedText.Length;
                if (_lastCommittedText.Length > 1 && beforeCaret.EndsWith(_lastCommittedText[..^1], StringComparison.Ordinal))
                    return _lastCommittedText.Length - 1;
            }
            return 0;
        }

        private int ComputeExtraBackspaceCountForDoubleTap()
        {
            if (!TryGetEditableTargetText(out string curText, out int caret))
                return Math.Max(0, _lastCommittedChars - 2);

            string beforeCaret = curText[..caret];
            if (!string.IsNullOrEmpty(_lastCommittedText))
            {
                if (beforeCaret.EndsWith(_lastCommittedText, StringComparison.Ordinal))
                    return Math.Max(0, _lastCommittedText.Length - 2);
                if (_lastCommittedText.Length > 1 && beforeCaret.EndsWith(_lastCommittedText[..^1], StringComparison.Ordinal))
                    return Math.Max(0, _lastCommittedText.Length - 2);
            }
            return 0;
        }

        private void SyncWithTargetText()
        {
            var tgt = _vk.TargetText;
            if (tgt == null || tgt.IsDestroyed || tgt.IsRemoved)
            {
                if (_lastObservedCaret != -2)
                {
                    _lastObservedText = string.Empty;
                    _lastObservedCaret = -2;
                    _lastCommitMod = false;
                    _lastCommittedChars = 0;
                    _lastCommittedText = string.Empty;
                }
                return;
            }
            if (!string.IsNullOrEmpty(tgt.MaskPattern))
                return;

            string curText = tgt.Text ?? string.Empty;
            int curCaret = tgt.CaretPosition;
            if (curText == _lastObservedText && curCaret == _lastObservedCaret)
                return;

            _lastObservedText = curText;
            _lastObservedCaret = curCaret;

            var ctx = GeometricSwipeEngine.ExtractCaretContext(curText, curCaret);
            _prevWord = ctx.PrevWord;

            if (_lastCommitMod && !string.IsNullOrEmpty(_lastCommittedText))
            {
                string beforeCaret = curText[..ctx.Caret];
                bool matchesFull = beforeCaret.EndsWith(_lastCommittedText, StringComparison.Ordinal);
                bool matchesOneTrimmed = _bkspSw.IsRunning && _bkspSw.ElapsedMilliseconds <= 900
                    && _lastCommittedText.Length > 1
                    && beforeCaret.EndsWith(_lastCommittedText[..^1], StringComparison.Ordinal);
                if (!matchesFull && !matchesOneTrimmed)
                {
                    _lastCommitMod = false;
                    _lastCommittedChars = 0;
                    _lastCommittedText = string.Empty;
                }
            }

            if (_stroke.Count == 0 && !_lastCommitMod)
            {
                _tapBuffer = ctx.AtWordEnd ? ctx.ActiveWord : string.Empty;
                if (!string.IsNullOrEmpty(_tapBuffer))
                {
                    RefreshTapChips(suppressStatus: _stt.IsListening);
                    if (!_stt.IsListening)
                        SetStatus(_stSwipeMode?.Value == true ? $"Edit: {_tapBuffer}" : $"Tap: {_tapBuffer}");
                }
                else
                {
                    ResetDefaultChips();
                    if (!_stt.IsListening)
                        SetStatus(_stSwipeMode?.Value == true ? "Swipe ON - Drag or tap to edit" : "Ready - Tap Mode");
                }
            }
        }

        private void RefreshTapChips(bool suppressStatus = false)
        {
            if (Engine20k == null) return;
            var sugs = Engine20k.SuggestTap(_tapBuffer, _prevWord, UserDict, 4);
            for (int i = 0; i < 4; i++)
            {
                string lbl = i < sugs.Count ? sugs[i].Label : string.Empty;
                _currentChipWords[i] = lbl;
                if (_stChipLbl[i] != null) _stChipLbl[i]!.Value = lbl;
                if (_stChipIns[i] != null) _stChipIns[i]!.Value = string.Empty;
            }
            if (!suppressStatus)
                SetStatus($"Tap: {_tapBuffer}");
        }

        private void UpgradeKeyboardLayout()
        {
            if (_canvasSlot == null) return;

            ConfigureKeyVirtual("Key_Backspace", Key.Backspace, "\b", "\b", ignoreShift: true);
            ConfigureKeyVirtual("Key_Enter", Key.Return, "\n", "\n", ignoreShift: true);
            ConfigureKeyVirtual("Num_3_Ent", Key.KeypadEnter, "\n", "\n", ignoreShift: true);
            ConfigureKeyVirtual("Key_Space", Key.Space, " ", " ", ignoreShift: true);
            ConfigureKeyVirtual("Key_Tab", Key.Tab, "\t", "\t", ignoreShift: true);

            for (char ch = 'A'; ch <= 'Z'; ch++)
            {
                if (Enum.TryParse<Key>(ch.ToString(), out var keyVal))
                    ConfigureLetterKey(ch, keyVal);
            }

            (string Name, Key Key, string Lower, string Shift)[] symKeys =
            {
                ("Key_BackQuote", Key.BackQuote, "`", "~"),
                ("Key_1", Key.Alpha1, "1", "!"),
                ("Key_2", Key.Alpha2, "2", "@"),
                ("Key_3", Key.Alpha3, "3", "#"),
                ("Key_4", Key.Alpha4, "4", "$"),
                ("Key_5", Key.Alpha5, "5", "%"),
                ("Key_6", Key.Alpha6, "6", "^"),
                ("Key_7", Key.Alpha7, "7", "&"),
                ("Key_8", Key.Alpha8, "8", "*"),
                ("Key_9", Key.Alpha9, "9", "("),
                ("Key_0", Key.Alpha0, "0", ")"),
                ("Key_Minus", Key.Minus, "-", "_"),
                ("Key_Equals", Key.Equals, "=", "+"),
                ("Key_LBracket", Key.LeftBracket, "[", "{"),
                ("Key_RBracket", Key.RightBracket, "]", "}"),
                ("Key_Backslash", Key.Backslash, "\\", "|"),
                ("Key_Semicolon", Key.Semicolon, ";", ":"),
                ("Key_Quote", Key.Quote, "'", "\""),
                ("Key_Comma", Key.Comma, ",", "<"),
                ("Key_Period", Key.Period, ".", ">"),
                ("Key_Slash", Key.Slash, "/", "?"),
            };
            foreach (var s in symKeys)
                ConfigureKeyVirtual(s.Name, s.Key, s.Lower, s.Shift, ignoreShift: false);

            (string Name, Key Key, string Append)[] numKeys =
            {
                ("Num_0_/", Key.KeypadDivide, "/"),
                ("Num_0_*", Key.KeypadMultiply, "*"),
                ("Num_0_-", Key.KeypadMinus, "-"),
                ("Num_1_7", Key.Keypad7, "7"),
                ("Num_1_8", Key.Keypad8, "8"),
                ("Num_1_9", Key.Keypad9, "9"),
                ("Num_1_+", Key.KeypadPlus, "+"),
                ("Num_2_4", Key.Keypad4, "4"),
                ("Num_2_5", Key.Keypad5, "5"),
                ("Num_2_6", Key.Keypad6, "6"),
                ("Num_2_=", Key.KeypadEquals, "="),
                ("Num_3_1", Key.Keypad1, "1"),
                ("Num_3_2", Key.Keypad2, "2"),
                ("Num_3_3", Key.Keypad3, "3"),
                ("Num_4_0", Key.Keypad0, "0"),
                ("Num_4_.", Key.KeypadPeriod, "."),
            };
            foreach (var nk in numKeys)
                ConfigureKeyVirtual(nk.Name, nk.Key, nk.Append, nk.Append, ignoreShift: true);

            string[] ignoreShiftOnly =
            {
                "Fn_Esc", "Fn_F1", "Fn_F2", "Fn_F3", "Fn_F4", "Fn_F5", "Fn_F6", "Fn_F7",
                "Fn_F8", "Fn_F9", "Fn_F10", "Fn_F11", "Fn_F12", "Fn_Prt", "Fn_Del",
                "Key_Left", "Key_Up", "Key_Down", "Key_Right", "Key_LCtrl", "Key_LAlt", "Key_Caps",
                "Nav_0_0_Ins", "Nav_0_1_Home", "Nav_0_2_PgUp", "Nav_1_0_Del", "Nav_1_1_End", "Nav_1_2_PgDn",
                "Num_0_Num",
            };
            foreach (string name in ignoreShiftOnly)
            {
                var vk = FindKeySlot(name)?.GetComponent<VirtualKey>();
                if (vk != null) vk.IgnoreShift.Value = true;
            }

            foreach (string containerName in new[] { "Keys", "KeysAboveSwipe" })
            {
                var container = _canvasSlot.FindChild(containerName, false, false, 1);
                if (container == null) continue;
                foreach (var btn in container.GetComponentsInChildren<Button>())
                {
                    btn.ClearFocusOnPress.Value = false;
                    btn.PassThroughHorizontalMovement.Value = false;
                    btn.PassThroughVerticalMovement.Value = false;
                }
            }

            foreach (string shieldName in new[] { "BackgroundPanel", "Smart_PreviewBox" })
            {
                var shieldSlot = _canvasSlot.FindChild(shieldName, false, false, 2);
                if (shieldSlot == null) continue;
                var shieldBtn = shieldSlot.GetComponent<Button>() ?? shieldSlot.AttachComponent<Button>();
                shieldBtn.ClearFocusOnPress.Value = false;
                shieldBtn.PassThroughHorizontalMovement.Value = false;
                shieldBtn.PassThroughVerticalMovement.Value = false;
                shieldBtn.ColorDrivers.Clear();
            }

            var previewTxt = _canvasSlot.FindChild("Smart_PreviewBox", false, false, 2)
                ?.FindChild("TextPreview", false, false, 1)
                ?.GetComponent<Text>();
            if (previewTxt != null)
                previewTxt.ParseRichText.Value = false;
        }

        private Slot? FindKeySlot(string slotName) => _canvasSlot?.FindChild(slotName, false, false, 3);

        private void ConfigureKeyVirtual(string slotName, Key key, string lower, string shift, bool ignoreShift)
        {
            var vk = FindKeySlot(slotName)?.GetComponent<VirtualKey>();
            if (vk == null) return;
            vk.TargetKey.Value = key;
            vk.ShiftTargetKey.Value = key;
            vk.AppendString.Value = lower;
            vk.ShiftAppendString.Value = shift;
            vk.IgnoreShift.Value = ignoreShift;
        }

        private void ConfigureLetterKey(char ch, Key key)
        {
            var slot = FindKeySlot($"Key_{ch}");
            if (slot == null) return;
            foreach (var vk in slot.GetComponents<VirtualKey>())
            {
                if (vk.TargetKey.Value != Key.None)
                {
                    vk.TargetKey.Value = key;
                    vk.ShiftTargetKey.Value = key;
                    vk.AppendString.Value = char.ToLowerInvariant(ch).ToString();
                    vk.ShiftAppendString.Value = char.ToUpperInvariant(ch).ToString();
                    vk.IgnoreShift.Value = false;
                    break;
                }
            }
        }

        private void UpdateSwipePreviewChips(List<SwipeCandidate> cands)
        {
            for (int i = 0; i < 4; i++)
            {
                string w = i < cands.Count ? cands[i].Word : string.Empty;
                _currentChipWords[i] = w;
                if (_stChipLbl[i] != null) _stChipLbl[i]!.Value = w;
                if (_stChipIns[i] != null) _stChipIns[i]!.Value = string.Empty;
            }
            if (cands.Count > 0)
                SetStatus($"Swipe -> {cands[0].Word}");
        }

        private void ResetDefaultChips()
        {
            string[] defs = { "the", "hello", "thanks", "resonite" };
            for (int i = 0; i < 4; i++)
            {
                _currentChipWords[i] = defs[i];
                if (_stChipLbl[i] != null) _stChipLbl[i]!.Value = defs[i];
                if (_stChipIns[i] != null) _stChipIns[i]!.Value = string.Empty;
            }
        }

        private void SetStatus(string s)
        {
            if (_stStatus != null) _stStatus.Value = s;
        }

        private void RunOnWorld(Action a)
        {
            if (_vk.IsRemoved || _vk.IsDestroyed) return;
            _vk.World.RunSynchronously(a);
        }

        private Button? FindKeyButton(string slotName)
        {
            var s = _canvasSlot?.FindChild(slotName, false, false, 3);
            return s?.GetComponent<Button>();
        }

        private static Sync<T>? FindStoreField<T>(Slot pfRoot, string storeSlotName)
        {
            var slot = pfRoot.FindChild(storeSlotName, false, false, 1);
            if (slot == null) return null;
            foreach (var comp in slot.Components)
            {
                if (comp.GetType().Name.Contains("Store", StringComparison.Ordinal))
                {
                    if (comp.TryGetField<T>("Value") is Sync<T> sf)
                        return sf;
                }
            }
            return null;
        }
    }
}
