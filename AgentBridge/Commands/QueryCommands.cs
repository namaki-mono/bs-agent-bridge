using System;
using System.Collections;
using System.Linq;
using AgentBridge.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AgentBridge.Commands
{
    /// <summary>
    /// find {name?, text?, component?, under?, inactive?: false, limit?: 30}: objects matching every filter given
    /// (case-insensitive contains; text is the object's own TMP text).
    /// </summary>
    internal class FindCommand : ICommand
    {
        public string Name => "find";

        public IEnumerator Run(JObject args, JObject result)
        {
            string name = (string)args["name"];
            string text = (string)args["text"];
            string component = (string)args["component"];
            bool inactive = (bool?)args["inactive"] ?? false;
            int limit = (int?)args["limit"] ?? 30;
            if (name == null && text == null && component == null)
                throw new BridgeException("Give at least one of name, text, component.");

            Transform under = null;
            if (args["under"] != null)
                under = SceneQuery.Resolve((string)args["under"]) ?? throw new BridgeException($"Nothing at path '{args["under"]}'.");

            var matches = new JArray();
            int total = 0;
            foreach (var t in SceneQuery.All(under))
            {
                var go = t.gameObject;
                if (!inactive && !go.activeInHierarchy) continue;
                if (name != null && t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (text != null)
                {
                    var own = SceneQuery.OwnText(go);
                    if (own == null || own.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                if (component != null && !go.GetComponents<Component>().Any(c =>
                        c != null && c.GetType().Name.Equals(component, StringComparison.OrdinalIgnoreCase))) continue;
                total++;
                if (matches.Count < limit)
                {
                    var d = SceneQuery.Describe(t);
                    var clickable = SceneQuery.ClickTarget(go);
                    if (clickable != null && clickable != go) d["clickable"] = SceneQuery.PathOf(clickable.transform);
                    matches.Add(d);
                }
            }
            result["count"] = total;
            result["matches"] = matches;
            yield break;
        }
    }

    /// <summary>
    /// tree {path?, depth?: 3, inactive?: false, limit?: 300}: the hierarchy under a path, with sizes, texts and
    /// text problems (collapsed / truncated / spills). Without a path: the scenes' root objects.
    /// </summary>
    internal class TreeCommand : ICommand
    {
        public string Name => "tree";

        private int _budget;
        private bool _cut;

        public IEnumerator Run(JObject args, JObject result)
        {
            int depth = (int?)args["depth"] ?? 3;
            bool inactive = (bool?)args["inactive"] ?? false;
            _budget = (int?)args["limit"] ?? 300;
            _cut = false;

            string path = (string)args["path"];
            if (path == null)
            {
                result["roots"] = new JArray(SceneQuery.Roots()
                    .Where(g => inactive || g.activeInHierarchy)
                    .Select(g => new JObject { ["path"] = "/" + g.name, ["scene"] = g.scene.name, ["active"] = g.activeInHierarchy, ["children"] = g.transform.childCount }));
                yield break;
            }

            var root = SceneQuery.Resolve(path) ?? throw new BridgeException($"Nothing at path '{path}'.");
            result["tree"] = Node(root, depth, inactive);
            if (_cut) result["truncated"] = true;
        }

        private JObject Node(Transform t, int depth, bool inactive)
        {
            _budget--;
            var o = SceneQuery.Describe(t);
            o.Remove("path");
            o["name"] = t.name;
            int shown = 0;
            if (depth > 0)
            {
                var children = new JArray();
                for (int i = 0; i < t.childCount; i++)
                {
                    var c = t.GetChild(i);
                    if (!inactive && !c.gameObject.activeInHierarchy) continue;
                    if (_budget <= 0) { _cut = true; break; }
                    children.Add(Node(c, depth - 1, inactive));
                    shown++;
                }
                if (children.Count > 0) o["children"] = children;
            }
            if (t.childCount > shown) o["more"] = t.childCount - shown;
            return o;
        }
    }
}
