using McLab;
using UnityEngine;

// Setup only. Neither generator runs while this script configures the scene.
[DisallowMultipleComponent]
public sealed class McQuickStart : MonoBehaviour
{
    [Tooltip("Assign a visible, opaque Unlit material compatible with this project.")]
    public Material surfaceMaterial;

    [SerializeField, HideInInspector] GameObject original;
    [SerializeField, HideInInspector] GameObject lab;

    [ContextMenu("1 - Show original")]
    public void ShowOriginal() => Show(true);

    [ContextMenu("2 - Run benchmark")]
    public void ShowBenchmark() => Show(false);

    void Show(bool preview)
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Stop Play Mode before switching modes.", this);
            return;
        }
        if (!surfaceMaterial)
        {
            Debug.LogError("Assign Surface Material to McQuickStart first.", this);
            return;
        }
        if (transform.parent || transform.position != Vector3.zero ||
            transform.rotation != Quaternion.identity || transform.localScale != Vector3.one)
        {
            Debug.LogError("Use a new empty root GameObject. Reset its Transform.", this);
            return;
        }
        if (!original) original = CreateOriginal();
        if (!lab) lab = CreateLab();
        original.GetComponent<MeshRenderer>().sharedMaterial = surfaceMaterial;
        lab.GetComponent<MeshRenderer>().sharedMaterial = surfaceMaterial;
        original.SetActive(preview);
        lab.SetActive(!preview);
        var cam = Camera.main;
        if (!cam)
        {
            var obj = new GameObject("Main Camera");
            obj.tag = "MainCamera";
            cam = obj.AddComponent<Camera>();
        }
        cam.orthographic = false;
        cam.fieldOfView = 60f;
        cam.transform.position = new Vector3(8, 24, -12);
        cam.transform.LookAt(new Vector3(8, 8, 8));
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(.05f, .09f, .14f);
#if UNITY_EDITOR
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        Debug.Log(preview ? "Original active. Press Play for a short preview." :
            "Benchmark active. Press Play, then check Console for MC Lab output.", this);
    }

    GameObject Surface(string title, Vector3 position)
    {
        var obj = new GameObject(title);
        obj.SetActive(false);
        obj.transform.SetParent(transform, false);
        obj.transform.localPosition = position;
        obj.AddComponent<MeshFilter>();
        obj.AddComponent<MeshRenderer>();
        return obj;
    }

    GameObject CreateOriginal()
    {
        var obj = Surface("Original", Vector3.zero);
        var density = obj.AddComponent<DensityFieldGenerator>();
        density.isPlanet = false;
        density.floorHeight = 0f;
        density.ceilHeight = 16f;
        density.numOctaves = 0;
        density.frequency = .16f;
        density.amplitude = 1.5f;
        density.lacurnarity = 2f;
        density.persistence = .5f;
        var iso = obj.AddComponent<IsofieldGenerator>();
        // Original uses floor(size / resolution) nodes and one fewer cell.
        iso.size = 16.5f;
        iso.resolution = .5f;
        iso.threshold = 8.125f;
        iso.colorGrad = new Gradient();
        return obj;
    }

    GameObject CreateLab()
    {
        var obj = Surface("Benchmark", new Vector3(8f, 8f, 8f));
        var surface = obj.AddComponent<McSurface>();
        surface.stage = Stage.S01Baseline;
        surface.cells = 32;
        surface.settings = Settings.Default;
        surface.settings.shape = Shape.Plane;
        surface.settings.size = 16f;
        surface.settings.threshold = 0f;
        surface.colors = new Gradient();
        var runner = obj.AddComponent<McBenchmark>();
        runner.scenario = McBenchmark.Test.FrozenField;
        runner.runOnStart = true;
        runner.sizes = new[] {32};
        runner.stages = System.Array.Empty<Stage>();
        runner.warmup = 2;
        runner.samples = 10;
        runner.repetitions = 1;
        return obj;
    }
}
