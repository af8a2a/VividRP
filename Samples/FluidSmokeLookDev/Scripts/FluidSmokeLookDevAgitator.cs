using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Samples.FluidSmokeLookDev
{
    /// <summary>
    /// Smoothly sweeps an interactive <c>VividFluidSmokeCollider</c> through the hero smoke plume
    /// to demonstrate real-time obstacle deflection and trailing vortex wakes. Disable <see cref="autoMove"/>
    /// to drag the sphere manually in SceneView.
    /// </summary>
    [ExecuteAlways]
    public sealed class FluidSmokeLookDevAgitator : MonoBehaviour
    {
        [Tooltip("Automatically sweep back and forth across the smoke plume.")]
        public bool autoMove = true;

        [Tooltip("Keep animating and repainting SceneView/GameView in Edit Mode so smoke billows live.")]
        public bool animateInEditMode = true;

        [Tooltip("Base center position for the sweep motion.")]
        public Vector3 centerPosition = new Vector3(-2.0f, 2.65f, 0.0f);

        [Tooltip("Sweep amplitude along local X / Y / Z (meters).")]
        public Vector3 amplitude = new Vector3(1.55f, 0.25f, 0.35f);

        [Tooltip("Oscillation frequency (radians/second).")]
        public float angularSpeed = 1.65f;

        private void Update()
        {
            if (!autoMove)
                return;

            if (!Application.isPlaying && !animateInEditMode)
                return;

            float t = Application.isPlaying
                ? Time.time
                : (float)Time.realtimeSinceStartupAsDouble;

            float x = Mathf.Sin(t * angularSpeed) * amplitude.x;
            float y = Mathf.Sin(t * angularSpeed * 2.0f) * amplitude.y;
            float z = Mathf.Cos(t * angularSpeed * 0.75f) * amplitude.z;
            transform.position = centerPosition + new Vector3(x, y, z);

#if UNITY_EDITOR
            if (!Application.isPlaying && animateInEditMode)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                SceneView.RepaintAll();
            }
#endif
        }
    }
}
