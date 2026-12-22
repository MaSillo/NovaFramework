#if UNITY_EDITOR
using System;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Build
{
    /// <summary>可独立批处理。任意断言失败均抛出异常，避免批处理误报成功。</summary>
    public static class UIGraphicsSelfTest
    {
        [MenuItem("Nova/AI/Self-Test UI Graphics", false, 221)]
        public static void Run()
        {
            int passed = 0;
            void Check(string name, bool result)
            {
                if (!result) throw new InvalidOperationException("[UIGraphicsSelfTest] FAIL " + name);
                passed++;
            }

            var root = new GameObject("Nova_UI_Graphics_Test", typeof(RectTransform), typeof(Canvas), typeof(Image));
            root.GetComponent<RectTransform>().sizeDelta = new Vector2(200, 200);
            var hit = new GameObject("Zone", typeof(RectTransform), typeof(UIRaycastZone));
            hit.transform.SetParent(root.transform, false);
            hit.GetComponent<RectTransform>().sizeDelta = new Vector2(100, 100);
            root.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var zone = hit.GetComponent<UIRaycastZone>();
                Check("zone.accept", zone.raycastTarget && zone.Raycast(Vector2.zero, null));
                var group = root.AddComponent<CanvasGroup>();
                group.blocksRaycasts = false;
                Check("zone.parent_block", !zone.Raycast(Vector2.zero, null));
                group.blocksRaycasts = true;
                Check("zone.reenable", zone.Raycast(Vector2.zero, null));

                var flip = root.AddComponent<UIFlip>();
                using (var mesh = new VertexHelper())
                {
                    Fill(mesh);
                    flip.Horizontal = true;
                    flip.ModifyMesh(mesh);
                    Check("flip.horizontal", Read(mesh, 0).position == new Vector3(-2, 8, 3));
                    Check("flip.uv", Read(mesh, 0).uv0.x == 0.25f);
                    flip.Horizontal = false;
                    flip.Vertical = true;
                    flip.ModifyMesh(mesh);
                    Check("flip.vertical", Read(mesh, 0).position == new Vector3(-2, -8, 3));
                    flip.enabled = false;
                    flip.ModifyMesh(mesh);
                    Check("flip.disabled", Read(mesh, 0).position.y == -8);

                    var effect = root.AddComponent<UIGradient>();
                    Fill(mesh);
                    effect.SetSpace(UIGradient.SpaceMode.Fit);
                    effect.SetColors(UIGradient.Direction.Horizontal, Color.red, Color.blue);
                    effect.ModifyMesh(mesh);
                    Check("gradient.horizontal", Read(mesh, 0).color.r == 255 && Read(mesh, 1).color.b == 255);
                    Check("gradient.alpha", Read(mesh, 0).color.a == 128);
                    Check("gradient.geometry", mesh.currentVertCount == 4 && mesh.currentIndexCount == 6);

                    Fill(mesh);
                    effect.SetColors(UIGradient.Direction.Vertical, Color.green, Color.red);
                    effect.ModifyMesh(mesh);
                    Check("gradient.vertical", Read(mesh, 1).color.g == 255 && Read(mesh, 2).color.r == 255);
                    Fill(mesh);
                    effect.SetSpace(UIGradient.SpaceMode.Split);
                    effect.SetColors(UIGradient.Direction.Diagonal, Color.red, Color.green, Color.blue, Color.black);
                    effect.ModifyMesh(mesh);
                    Check("gradient.split.top", Read(mesh, 0).color.b == 255 && Read(mesh, 1).color.b == 0);
                    Check("gradient.split.bottom", Read(mesh, 2).color.g == 255 && Read(mesh, 3).color.r == 255);
                    Fill(mesh);
                    effect.SetSpace(UIGradient.SpaceMode.Fit, -90);
                    effect.SetColors(UIGradient.Direction.Angle, Color.green, Color.blue);
                    effect.ModifyMesh(mesh);
                    Check("gradient.angle", Read(mesh, 0).color.g >= 254 && Read(mesh, 1).color.b >= 254);

                    Fill(mesh, 2);
                    effect.SetColors(UIGradient.Direction.Horizontal, Color.red, Color.blue);
                    effect.ModifyMesh(mesh);
                    var middle = Read(mesh, 0).color;
                    Check("gradient.zero_width", middle.r >= 127 && middle.b >= 127);
                    mesh.Clear();
                    effect.ModifyMesh(mesh);
                    Check("gradient.empty", mesh.currentVertCount == 0);
                }
                Debug.Log($"[UIGraphicsSelfTest] passed={passed} failed=0");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static UIVertex Read(VertexHelper mesh, int index)
        {
            var vertex = default(UIVertex);
            mesh.PopulateUIVertex(ref vertex, index);
            return vertex;
        }

        private static void Fill(VertexHelper mesh, float right = 12)
        {
            mesh.Clear();
            var vertices = new UIVertex[4];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = UIVertex.simpleVert;
                vertices[i].position = new Vector3(i == 1 || i == 2 ? right : 2, i < 2 ? 8 : -6, 3);
                vertices[i].color = new Color32(255, 255, 255, 128);
                vertices[i].uv0 = new Vector4(0.25f, 0.5f, 0, 0);
            }
            mesh.AddUIVertexQuad(vertices);
        }
    }
}
#endif
