using HuiYi.Speech;

namespace HuiYi.Tests;

/// These tests drive the real VAD with synthetic samples. CI supplies only the small VAD model.
internal sealed class RecordingVadFact : FactAttribute
{
    private const string ModelDirectory = "HUIYI_RECORDING_TEST_MODELS";

    public RecordingVadFact()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ModelDirectory)))
            Skip = $"Set {ModelDirectory} to a directory containing silero_vad.onnx.";
    }

    public static ModelStore Models(string? fallbackDirectory = null)
    {
        var directory = Environment.GetEnvironmentVariable(ModelDirectory);
        if (string.IsNullOrEmpty(directory) && fallbackDirectory != null) return new ModelStore(fallbackDirectory);
        var models = new ModelStore(directory);
        if (!File.Exists(models.Vad)) throw new FileNotFoundException($"{ModelDirectory} must contain silero_vad.onnx.", models.Vad);
        return models;
    }
}
