using UnityEngine;

namespace LightLag
{
    /// <summary>
    /// Holds a <see cref="ControlTypes.MAP_UI"/> lock while the pointer is over a window. Stock's map
    /// click on the vessel's own orbit (the add-maneuver menu, in <c>OrbitTargeter.LateUpdate</c>)
    /// asks only <see cref="InputLockManager"/>, not uGUI's raycasts, so without the lock a click on a
    /// window over that orbit reaches the orbit too. ClickThroughBlocker does this for IMGUI windows
    /// only. Call <see cref="Update"/> from the owner's <c>Update</c>, which runs before that
    /// <c>LateUpdate</c>, and <see cref="Release"/> when the owner goes.
    /// </summary>
    internal sealed class ClickBlock
    {
        private readonly string _id;
        private bool _held;

        public ClickBlock(string id) => _id = id;

        public void Update(RectTransform window)
        {
            bool over = window != null && window.gameObject.activeInHierarchy && Contains(window);
            if (over == _held) return;
            // A click that just closed the window is still this frame's: the lock lasts out the frame of the button's release.
            if (!over && (Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1))) return;
            if (over) InputLockManager.SetControlLock(ControlTypes.MAP_UI, _id);
            else InputLockManager.RemoveControlLock(_id);
            _held = over;
        }

        public void Release()
        {
            if (_held) InputLockManager.RemoveControlLock(_id);
            _held = false;
        }

        private static bool Contains(RectTransform window)
        {
            Canvas canvas = window.GetComponentInParent<Canvas>()?.rootCanvas;
            Camera camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            return RectTransformUtility.RectangleContainsScreenPoint(window, Input.mousePosition, camera);
        }
    }
}
