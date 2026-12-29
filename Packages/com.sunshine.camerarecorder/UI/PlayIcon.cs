using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>A triangle that points to the right and fills its rectangle.</summary>
    [AddComponentMenu("")]
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class PlayIcon : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            Rect rect = GetPixelAdjustedRect();
            mesh.Clear();
            mesh.AddVert(new Vector3(rect.xMin, rect.yMin), color, Vector2.zero);
            mesh.AddVert(new Vector3(rect.xMin, rect.yMax), color, Vector2.zero);
            mesh.AddVert(new Vector3(rect.xMax, rect.center.y), color, Vector2.zero);
            mesh.AddTriangle(0, 1, 2);
        }
    }
}
