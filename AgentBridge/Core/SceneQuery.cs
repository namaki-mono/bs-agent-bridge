using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HMUI;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace AgentBridge.Core
{
    /// <summary>Finding GameObjects across every loaded scene (DontDestroyOnLoad included) and describing them.</summary>
    internal static class SceneQuery
    {
        private static readonly Regex Tags = new Regex("<[^>]*>", RegexOptions.Compiled);

        public static IEnumerable<GameObject> Roots()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var go in scene.GetRootGameObjects()) yield return go;
            }
            if (Bridge.Instance != null)
                foreach (var go in Bridge.Instance.gameObject.scene.GetRootGameObjects()) yield return go;
        }

        /// <summary>Every object under the roots, depth first, inactive ones included.</summary>
        public static IEnumerable<Transform> All(Transform under = null)
        {
            var stack = new Stack<Transform>();
            if (under != null) stack.Push(under);
            else foreach (var root in Roots().Reverse()) stack.Push(root.transform);
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                yield return t;
                for (int i = t.childCount - 1; i >= 0; i--) stack.Push(t.GetChild(i));
            }
        }

        /// <summary>"/Root/Child/Grandchild", with "Name[n]" (sibling order) wherever a name repeats among siblings.</summary>
        public static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (var p = t; p != null; p = p.parent)
            {
                var siblings = p.parent != null ? Children(p.parent) : Roots().Select(g => g.transform);
                int index = 0, count = 0;
                foreach (var s in siblings)
                {
                    if (s.name != p.name) continue;
                    if (s == p) index = count;
                    count++;
                }
                parts.Add(count > 1 ? $"{p.name}[{index}]" : p.name);
            }
            parts.Reverse();
            return "/" + string.Join("/", parts);
        }

        /// <summary>
        /// Resolve a path from <see cref="PathOf"/>. "Name[n]" is the n-th sibling (from 0) with that name; a bare
        /// name that repeats tries each sibling in turn, so it still resolves when only one branch has the rest.
        /// </summary>
        public static Transform Resolve(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var parts = path.Trim('/').Split('/');
            return Resolve(Roots().Select(g => g.transform).ToList(), parts, 0);
        }

        private static Transform Resolve(List<Transform> level, string[] parts, int i)
        {
            ParseIndex(parts[i], out string name, out int index, out bool indexed);
            var matches = level.Where(t => t.name == name).ToList();
            if (indexed) matches = index < matches.Count ? new List<Transform> { matches[index] } : new List<Transform>();
            else matches = matches.OrderByDescending(t => t.gameObject.activeInHierarchy).ToList();
            foreach (var m in matches)
            {
                if (i == parts.Length - 1) return m;
                var found = Resolve(Children(m).ToList(), parts, i + 1);
                if (found != null) return found;
            }
            return null;
        }

        private static void ParseIndex(string raw, out string name, out int index, out bool indexed)
        {
            index = 0;
            name = raw;
            var m = Regex.Match(raw, @"^(.*)\[(\d+)\]$");
            indexed = m.Success;
            if (m.Success)
            {
                name = m.Groups[1].Value;
                index = int.Parse(m.Groups[2].Value);
            }
        }

        /// <summary>The first active object whose own text contains <paramref name="text"/> (exact matches first).</summary>
        public static Transform FindText(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new BridgeException("Empty text.");
            Transform partial = null;
            foreach (var t in All())
            {
                if (!t.gameObject.activeInHierarchy) continue;
                var own = OwnText(t.gameObject);
                if (own == null) continue;
                if (string.Equals(own, text, StringComparison.OrdinalIgnoreCase)) return t;
                if (partial == null && own.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) partial = t;
            }
            return partial;
        }

        private static IEnumerable<Transform> Children(Transform t)
        {
            for (int i = 0; i < t.childCount; i++) yield return t.GetChild(i);
        }

        public static string PlainText(string s) => s == null ? null : Tags.Replace(s, "").Trim();

        /// <summary>The object's own visible text (its TMP text), without rich-text tags.</summary>
        public static string OwnText(GameObject go)
        {
            var tmp = go.GetComponent<TMP_Text>();
            return tmp != null ? PlainText(tmp.text) : null;
        }

        /// <summary>All text in the object and its active children, joined (used to match buttons by label).</summary>
        public static string AllText(GameObject go)
        {
            var sb = new StringBuilder();
            foreach (var tmp in go.GetComponentsInChildren<TMP_Text>(false))
            {
                var s = PlainText(tmp.text);
                if (string.IsNullOrEmpty(s)) continue;
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(s);
            }
            return sb.ToString();
        }

        /// <summary>
        /// The object to click for a path or a label: the clickable thing at or above a match.
        /// With a label, prefers an exact text match, then a contains match, among active objects.
        /// </summary>
        public static GameObject FindClickable(JObject args)
        {
            string path = (string)args["path"];
            string text = (string)args["text"];
            int index = (int?)args["index"] ?? 0;
            if (path != null)
            {
                var t = Resolve(path) ?? throw new BridgeException($"Nothing at path '{path}'.");
                return ClickTarget(t.gameObject)
                    ?? throw new BridgeException($"Nothing at or above '{path}' takes a click (no Selectable or pointer handler).");
            }
            if (text == null) throw new BridgeException("Give 'path' or 'text'.");

            var candidates = new List<(GameObject target, bool exact)>();
            var unclickable = new List<(Transform label, bool exact)>();
            foreach (var t in All())
            {
                if (!t.gameObject.activeInHierarchy) continue;
                var own = OwnText(t.gameObject);
                if (string.IsNullOrEmpty(own)) continue;
                bool exact = string.Equals(own, text, StringComparison.OrdinalIgnoreCase);
                if (!exact && own.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var target = ClickTarget(t.gameObject);
                if (target == null)
                {
                    unclickable.Add((t, exact));
                    continue;
                }
                int seen = candidates.FindIndex(c => c.target == target);
                if (seen >= 0)
                {
                    if (exact) candidates[seen] = (target, true);
                    continue;
                }
                candidates.Add((target, exact));
            }
            // Only when no label is clickable itself: a caption next to its clickable (a cover image above a name)
            if (candidates.Count == 0)
            {
                foreach (var (label, exact) in unclickable)
                {
                    var near = NearbyClickable(label);
                    if (near != null && !candidates.Any(c => c.target == near)) candidates.Add((near, exact));
                }
            }
            var ordered = candidates.OrderByDescending(c => c.exact).Select(c => c.target).ToList();
            if (ordered.Count == 0) throw new BridgeException($"No active clickable object with text '{text}'.");
            if (index >= ordered.Count) throw new BridgeException($"Only {ordered.Count} clickable matches for '{text}'.");
            return ordered[index];
        }

        /// <summary>
        /// For a label that isn't itself clickable (a caption under a clickable cover image): the one usable clickable
        /// among its parent's descendants, or its grandparent's when that is a small group (a cell, not a whole view).
        /// Null when there are none or several.
        /// </summary>
        public static GameObject NearbyClickable(Transform label)
        {
            const int MaxGroup = 12;
            var scope = label.parent;
            for (int level = 0; level < 2 && scope != null; level++, scope = scope.parent)
            {
                if (level > 0 && All(scope).Skip(MaxGroup).Any()) return null;
                var found = new HashSet<GameObject>();
                foreach (var t in All(scope))
                {
                    if (t == label || !t.gameObject.activeInHierarchy) continue;
                    if (IsUsableClickable(t.gameObject)) found.Add(t.gameObject);
                    if (found.Count > 1) return null; // ambiguous: say so rather than guess
                }
                if (found.Count == 1) return found.First();
            }
            return null;
        }

        private static bool IsUsableClickable(GameObject go)
        {
            var sel = go.GetComponent<Selectable>();
            if (sel != null) return sel.enabled && sel.IsInteractable() && !(sel is Scrollbar);
            foreach (var handler in go.GetComponents<IPointerClickHandler>())
                if (handler is Behaviour b && b.enabled) return true;
            return false;
        }

        /// <summary>The nearest object at or above that handles a pointer click (a Selectable, HMUI cell, etc.).</summary>
        public static GameObject ClickTarget(GameObject go) =>
            ExecuteEvents.GetEventHandler<IPointerClickHandler>(go)
            ?? go.GetComponentInParent<Selectable>()?.gameObject
            ?? ExecuteEvents.GetEventHandler<IPointerDownHandler>(go);

        /// <summary>
        /// The combined effect of the CanvasGroups at and above an object, as Unity applies them: alpha multiplies,
        /// interactable and blocksRaycasts are AND-ed, and a group with ignoreParentGroups stops the climb.
        /// </summary>
        public static void GroupState(GameObject go, out float alpha, out bool interactable, out bool raycasts)
        {
            alpha = 1f;
            interactable = true;
            raycasts = true;
            for (var t = go.transform; t != null; t = t.parent)
            {
                bool stop = false;
                foreach (var group in t.GetComponents<CanvasGroup>())
                {
                    if (!group.enabled) continue;
                    alpha *= group.alpha;
                    interactable &= group.interactable;
                    raycasts &= group.blocksRaycasts;
                    stop |= group.ignoreParentGroups;
                }
                if (stop) break;
            }
        }

        public static JArray Components(GameObject go) =>
            new JArray(go.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name).Distinct());

        /// <summary>A short description of one object, for find / tree / click results.</summary>
        public static JObject Describe(Transform t, bool withComponents = true)
        {
            var go = t.gameObject;
            var o = new JObject
            {
                ["path"] = PathOf(t),
                ["active"] = go.activeInHierarchy,
            };
            if (withComponents) o["components"] = Components(go);
            var text = OwnText(go);
            if (!string.IsNullOrEmpty(text)) o["text"] = text;
            if (t is RectTransform rt)
            {
                o["size"] = new JArray(Round(rt.rect.width), Round(rt.rect.height));
                AddTextChecks(o, go, rt);
            }
            var sel = go.GetComponent<Selectable>();
            if (sel != null) o["interactable"] = sel.IsInteractable();
            if (go.activeInHierarchy && t is RectTransform)
            {
                GroupState(go, out float alpha, out bool canInteract, out bool raycasts);
                if (alpha < 0.01f) o["hidden"] = true;
                if (!canInteract || !raycasts) o["blocked"] = true;
            }
            var aim = AimPoint(t);
            o["world"] = Vec(aim);
            var screen = ScreenPoint(aim);
            if (screen != null) o["screen"] = screen;
            return o;
        }

        /// <summary>
        /// Flags the text sizing bugs that BSML layouts hit: text drawn past its box, text cut off, or a rect squeezed
        /// to nothing. "Its box" is its own rect or its parent's, whichever is bigger, so a glyph wider than its
        /// text rect but centered inside its button isn't flagged, and descenders get a little slack.
        /// </summary>
        private static void AddTextChecks(JObject o, GameObject go, RectTransform rt)
        {
            var tmp = go.GetComponent<TMP_Text>();
            if (tmp == null || string.IsNullOrEmpty(PlainText(tmp.text))) return;
            var problems = new JArray();
            var own = rt.rect;
            if (own.width < 1f || own.height < 1f) problems.Add("collapsed");

            // Only an active text has a generated mesh to measure
            var info = tmp.textInfo;
            if (go.activeInHierarchy && info != null && info.characterCount > 0)
            {
                if (IsCutOff(tmp, info)) problems.Add("truncated");

                if (tmp.overflowMode == TextOverflowModes.Overflow)
                {
                    var b = tmp.textBounds;
                    var box = own;
                    // A button's or list cell's label may draw past its own (often tiny) rect as long as it stays
                    // inside the control. Free text is measured against its own rect: drawing past it is the
                    // classic spill over neighboring controls.
                    var control = ClickableAbove(rt);
                    if (control != null)
                    {
                        // Everything from the text up to the control: its label may use the whole control
                        float xMin = own.xMin, yMin = own.yMin, xMax = own.xMax, yMax = own.yMax;
                        var corners = new Vector3[4];
                        for (var p = rt.parent; p != null; p = p.parent)
                        {
                            if (p is RectTransform prt)
                            {
                                prt.GetWorldCorners(corners);
                                foreach (var corner in corners)
                                {
                                    Vector2 q = rt.InverseTransformPoint(corner);
                                    xMin = Mathf.Min(xMin, q.x); yMin = Mathf.Min(yMin, q.y);
                                    xMax = Mathf.Max(xMax, q.x); yMax = Mathf.Max(yMax, q.y);
                                }
                            }
                            if (p == control) break;
                        }
                        box = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
                    }
                    const float tolW = 0.5f;
                    float tolH = Mathf.Max(0.5f, tmp.fontSize * 0.15f);
                    if (b.min.x < box.xMin - tolW || b.max.x > box.xMax + tolW) problems.Add("spills width");
                    if (b.min.y < box.yMin - tolH || b.max.y > box.yMax + tolH) problems.Add("spills height");
                }
            }
            if (problems.Count > 0) o["textProblems"] = problems;
        }

        /// <summary>
        /// Whether characters are actually hidden. TMP's Ellipsis and Truncate modes lay out fewer characters than the
        /// source has (Ellipsis ends on "…" instead), so compare the laid-out count with the tag-free source.
        /// Other clipping modes report where the overflow starts.
        /// </summary>
        private static bool IsCutOff(TMP_Text tmp, TMP_TextInfo info)
        {
            if (!tmp.isTextOverflowing) return false;
            switch (tmp.overflowMode)
            {
                case TextOverflowModes.Overflow:
                    return false;
                case TextOverflowModes.Ellipsis:
                case TextOverflowModes.Truncate:
                    string source = Tags.Replace(tmp.text ?? "", "").TrimEnd();
                    if (info.characterCount < source.Length) return true;
                    return tmp.overflowMode == TextOverflowModes.Ellipsis
                        && info.characterInfo[info.characterCount - 1].character == '…' && !source.EndsWith("…");
                default:
                    return tmp.firstOverflowCharacterIndex >= 0 && tmp.firstOverflowCharacterIndex < info.characterCount;
            }
        }

        /// <summary>The control a text labels: a clickable or list cell up to three levels above it, else null.</summary>
        private static Transform ClickableAbove(Transform text)
        {
            var p = text.parent;
            for (int i = 0; i < 3 && p != null; i++, p = p.parent)
                if (p.GetComponent<Selectable>() != null || p.GetComponent<IPointerClickHandler>() != null) return p;
            return null;
        }

        /// <summary>
        /// Where a UI element is drawn in the world: its rect center, bent like HMUI bends curved canvases
        /// (CurvedCanvasSettings.TransformPointFromCanvasTo3D). Non-UI objects use their position.
        /// </summary>
        public static Vector3 AimPoint(Transform t) => Surface(t, out _);

        /// <summary>
        /// The drawn center of a UI element (see <see cref="AimPoint"/>) and the direction a viewer looks to face it
        /// square on: the canvas forward, or on a curved canvas the direction from the curve's center through the point.
        /// Null direction for non-UI objects.
        /// </summary>
        public static Vector3 Surface(Transform t, out Vector3? viewDir)
        {
            viewDir = null;
            if (!(t is RectTransform rt)) return t.position;
            var world = rt.TransformPoint(rt.rect.center);
            // Like HMUI's CurvedCanvasSettingsHelper: the element's own canvas first, then the root canvas
            var canvas = rt.GetComponentInParent<Canvas>();
            if (canvas == null) return world;
            var curve = canvas.GetComponent<CurvedCanvasSettings>();
            if (curve == null)
            {
                canvas = canvas.rootCanvas;
                curve = canvas.GetComponent<CurvedCanvasSettings>();
            }
            var ct = canvas.transform;
            if (curve == null || curve.radius <= 0.01f)
            {
                viewDir = ct.forward;
                return world;
            }
            var local = ct.InverseTransformPoint(world);
            float r = curve.radius;
            var bent = new Vector3(Mathf.Sin(local.x / r) * r, local.y, Mathf.Cos(local.x / r) * r - r + local.z);
            var center = new Vector3(0f, local.y, -r);
            viewDir = ct.TransformDirection(bent - center).normalized;
            return ct.TransformPoint(bent);
        }

        /// <summary>The point on the desktop screenshot, in pixels from the top left, or null if behind the camera.</summary>
        public static JArray ScreenPoint(Vector3 world)
        {
            var cam = Camera.main;
            if (cam == null) return null;
            var p = cam.WorldToScreenPoint(world);
            if (p.z <= 0) return null;
            return new JArray(Mathf.RoundToInt(p.x), Mathf.RoundToInt(Screen.height - p.y));
        }

        public static double Round(float v) => Math.Round(v, 2);

        public static JArray Vec(Vector3 v) => new JArray(Round(v.x), Round(v.y), Round(v.z));

        public static Vector3? ReadVec(JToken token)
        {
            if (!(token is JArray a) || a.Count != 3) return null;
            return new Vector3((float)a[0], (float)a[1], (float)a[2]);
        }
    }
}
