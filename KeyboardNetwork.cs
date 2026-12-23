using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>
/// Runs a makes-sense typing model: a small Llama that reads one character at a time and scores the next one.
/// The weights are the signed bytes a keyboard's own controller would hold.
/// </summary>
internal sealed class KeyboardNetwork
{
    internal const int Symbols = 43, Context = 64;
    private const int Query = 0, Key = 1, Value = 2, Output = 3, Gate = 4, Up = 5, Down = 6;

    private sealed record Layer(float[] LookNorm, float[] ThinkNorm, float[][] Linear, float[] Keys, float[] Values);

    private readonly int width, hidden, heads, headSize;
    private readonly float[] symbols, finalNorm, cosine, sine;
    private readonly Layer[] layers;
    private readonly float[] state, normal, query, mixed, part, gate, up, weights = new float[Context];

    /// <summary>How many characters the model currently remembers.</summary>
    internal int Length { get; private set; }

    internal KeyboardNetwork(string path)
    {
        using var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)));
        // MKS1 holds each size in one byte and is what the firmware reads. MKS2 is the same with two bytes, for wider models.
        string magic = new(reader.ReadChars(4));
        if (magic is not ("MKS1" or "MKS2")) throw Unusable();
        int Size() => magic == "MKS1" ? reader.ReadByte() : reader.ReadUInt16();
        int symbolCount = Size();
        width = Size();
        int layerCount = Size();
        heads = Size();
        hidden = Size();
        int context = Size();
        if (magic == "MKS1") reader.ReadUInt16();
        float theta = reader.ReadSingle();
        if (symbolCount != Symbols || context != Context || width == 0 || heads == 0 || width % heads != 0 || width / heads % 2 != 0) throw Unusable();
        headSize = width / heads;
        long rest = layerCount * (4L * width * width + 3L * width * hidden + 2 * width + 9 * 4) + (Symbols + 1L) * width + 2 * 4;
        if (reader.BaseStream.Length - reader.BaseStream.Position != rest) throw Unusable();

        symbols = Table(Symbols * width);
        layers = new Layer[layerCount];
        for (int layer = 0; layer < layerCount; layer++)
        {
            var look = Table(width);
            var linear = new float[7][];
            for (int i = Query; i <= Output; i++) linear[i] = Table(width * width);
            var think = Table(width);
            for (int i = Gate; i <= Down; i++) linear[i] = Table(width * hidden);
            layers[layer] = new(look, think, linear, new float[Context * width], new float[Context * width]);
        }
        finalNorm = Table(width);
        (state, normal, query, mixed, part) = (new float[width], new float[width], new float[width], new float[width], new float[width]);
        (gate, up) = (new float[hidden], new float[hidden]);
        int half = headSize / 2;
        (cosine, sine) = (new float[Context * half], new float[Context * half]);
        for (int position = 0; position < Context; position++)
            for (int pair = 0; pair < half; pair++)
                (sine[position * half + pair], cosine[position * half + pair]) = MathF.SinCos(position * MathF.Pow(theta, -2f * pair / headSize));

        float[] Table(int count)
        {
            float step = reader.ReadSingle();
            var table = new float[count];
            for (int i = 0; i < count; i++) table[i] = reader.ReadSByte() * step;
            return table;
        }
        InvalidDataException Unusable() => new($"{Path.GetFileName(path)} is not a typing model Midna can run.");
    }

    internal void Truncate(int length) => Length = Math.Min(Length, length);

    /// <summary>Reads one symbol and leaves the log-probability of each symbol that could follow in <paramref name="next"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void Step(int symbol, Span<float> next)
    {
        int at = Length++;
        symbols.AsSpan(symbol * width, width).CopyTo(state);
        foreach (var layer in layers)
        {
            Normalize(layer.LookNorm, state, normal);
            var key = layer.Keys.AsSpan(at * width, width);
            Multiply(layer.Linear[Query], normal, query);
            Multiply(layer.Linear[Key], normal, key);
            Multiply(layer.Linear[Value], normal, layer.Values.AsSpan(at * width, width));
            Rotate(query, at);
            Rotate(key, at);
            Look(layer, at);
            Multiply(layer.Linear[Output], mixed, part);
            for (int i = 0; i < width; i++) state[i] += part[i];

            Normalize(layer.ThinkNorm, state, normal);
            Multiply(layer.Linear[Gate], normal, gate);
            Multiply(layer.Linear[Up], normal, up);
            for (int i = 0; i < hidden; i++) gate[i] = gate[i] / (1 + MathF.Exp(-gate[i])) * up[i];
            Multiply(layer.Linear[Down], gate, part);
            for (int i = 0; i < width; i++) state[i] += part[i];
        }
        Normalize(finalNorm, state, normal);
        Multiply(symbols, normal, next);
        float best = float.NegativeInfinity, total = 0;
        foreach (float score in next) best = Math.Max(best, score);
        foreach (float score in next) total += MathF.Exp(score - best);
        float shift = best + MathF.Log(total);
        for (int i = 0; i < next.Length; i++) next[i] -= shift;
    }

    /// <summary>Each head mixes what earlier characters left behind, by how well they match what this one looks for.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Look(Layer layer, int at)
    {
        float shrink = 1 / MathF.Sqrt(headSize);
        for (int from = 0; from < width; from += headSize)
        {
            var wanted = query.AsSpan(from, headSize);
            float best = float.NegativeInfinity, total = 0;
            for (int t = 0; t <= at; t++)
            {
                weights[t] = Dot(wanted, layer.Keys.AsSpan(t * width + from, headSize)) * shrink;
                best = Math.Max(best, weights[t]);
            }
            for (int t = 0; t <= at; t++) total += weights[t] = MathF.Exp(weights[t] - best);
            var mix = mixed.AsSpan(from, headSize);
            mix.Clear();
            for (int t = 0; t <= at; t++)
            {
                float share = weights[t] / total;
                var value = layer.Values.AsSpan(t * width + from, headSize);
                for (int i = 0; i < mix.Length; i++) mix[i] += share * value[i];
            }
        }
    }

    private static void Normalize(float[] gain, float[] input, float[] output)
    {
        float scale = 1 / MathF.Sqrt(Dot(input, input) / input.Length + 1e-6f);
        for (int i = 0; i < output.Length; i++) output[i] = input[i] * scale * gain[i];
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Multiply(float[] table, ReadOnlySpan<float> input, Span<float> output)
    {
        for (int row = 0; row < output.Length; row++) output[row] = Dot(table.AsSpan(row * input.Length, input.Length), input);
    }

    /// <summary>Marks a character's position by turning each head's pairs.</summary>
    private void Rotate(Span<float> vector, int position)
    {
        int half = headSize / 2;
        for (int from = 0; from < width; from += headSize)
            for (int pair = 0; pair < half; pair++)
            {
                float c = cosine[position * half + pair], s = sine[position * half + pair];
                float a = vector[from + pair], b = vector[from + pair + half];
                vector[from + pair] = a * c - b * s;
                vector[from + pair + half] = b * c + a * s;
            }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Dot(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        var a = MemoryMarshal.Cast<float, Vector<float>>(left);
        var b = MemoryMarshal.Cast<float, Vector<float>>(right);
        var sums = Vector<float>.Zero;
        for (int i = 0; i < a.Length && i < b.Length; i++) sums += a[i] * b[i];
        float sum = Vector.Sum(sums);
        for (int i = a.Length * Vector<float>.Count; i < left.Length; i++) sum += left[i] * right[i];
        return sum;
    }
}
