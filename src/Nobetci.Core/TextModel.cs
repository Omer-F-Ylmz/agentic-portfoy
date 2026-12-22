using System.Buffers.Binary;
using System.Text;

namespace Nobetci.Core;

/// <param name="Emergency">Probability that the message is about danger right now.</param>
/// <param name="Kind">The most likely danger, meaningful when <paramref name="Emergency"/> is high.</param>
/// <param name="Subjects">Share of every subject; they add up to one.</param>
public sealed record TextReading(double Emergency, EmergencyKind Kind, IReadOnlyDictionary<Category, double> Subjects);

/// <summary>
/// A small linear model that runs inside the process: no network, no key, no cost, the same answer every time. People often
/// describe a danger without naming it ("the stairwell is all white, we cannot get down"), which no list of words can cover.
/// It is trained by tools/nobetci-siniflayici/egit.py, and this class cuts and hashes a text exactly as the trainer does.
/// </summary>
public sealed class TextModel
{
    private static readonly EmergencyKind[] Kinds = [EmergencyKind.Gas, EmergencyKind.Fire, EmergencyKind.TrappedInElevator, EmergencyKind.Flood, EmergencyKind.Electric, EmergencyKind.Structure, EmergencyKind.Medical, EmergencyKind.Crime];

    private static readonly Category[] Subjects =
        [Category.Elevator, Category.Water, Category.Electric, Category.Heating, Category.Cleaning, Category.Security, Category.Parking, Category.Garden, Category.Noise, Category.Dues, Category.Management];

    private sealed record Row(float Scale, float Bias, sbyte[] Weights);

    private readonly int _bits;
    private readonly Row[] _kinds;
    private readonly Row[] _subjects;

    private static readonly TextReading Nothing = new(0, EmergencyKind.Medical, Subjects.ToDictionary(s => s, _ => 1.0 / Subjects.Length));

    public static TextModel Default { get; } = Open();

    /// <summary>Chosen by cross validation on the training data, never on the test sets.</summary>
    public double Threshold { get; }

    private TextModel(ReadOnlySpan<byte> file)
    {
        if (!file.StartsWith("NBT1"u8)) throw new InvalidDataException("Sınıflayıcı dosyası tanınmadı.");
        _bits = BinaryPrimitives.ReadInt32LittleEndian(file[4..]);
        var kinds = BinaryPrimitives.ReadInt32LittleEndian(file[8..]);
        var subjects = BinaryPrimitives.ReadInt32LittleEndian(file[12..]);
        Threshold = BinaryPrimitives.ReadSingleLittleEndian(file[16..]);
        if (kinds != Kinds.Length + 1 || subjects != Subjects.Length || _bits is < 10 or > 20) throw new InvalidDataException("Sınıflayıcı dosyası bu sürüme ait değil.");
        var size = 1 << _bits;
        if (file.Length != 20 + (long)(kinds + subjects) * (8 + size)) throw new InvalidDataException("Sınıflayıcı dosyası eksik.");
        var at = 20;
        _kinds = new Row[kinds];
        _subjects = new Row[subjects];
        for (var i = 0; i < kinds + subjects; i++, at += 8 + size)
        {
            var row = new Row(BinaryPrimitives.ReadSingleLittleEndian(file[at..]), BinaryPrimitives.ReadSingleLittleEndian(file[(at + 4)..]), new sbyte[size]);
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, sbyte>(file.Slice(at + 8, size)).CopyTo(row.Weights);
            if (i < kinds) _kinds[i] = row;
            else _subjects[i - kinds] = row;
        }
    }

    public TextReading Read(string? text)
    {
        var pieces = Pieces(TrFold.Speech(text));
        if (pieces.Length == 0) return Nothing;
        var danger = Share(_kinds, pieces);
        var subject = Share(_subjects, pieces);
        var kind = 1;
        for (var i = 2; i < danger.Length; i++)
            if (danger[i] > danger[kind]) kind = i;
        return new TextReading(1 - danger[0], Kinds[kind - 1], Subjects.Zip(subject).ToDictionary(x => x.First, x => x.Second));
    }

    private static double[] Share(Row[] rows, int[] pieces)
    {
        var length = pieces.Length == 0 ? 0 : 1 / Math.Sqrt(pieces.Length);
        var z = new double[rows.Length];
        for (var r = 0; r < rows.Length; r++)
        {
            long sum = 0;
            foreach (var p in pieces) sum += rows[r].Weights[p];
            z[r] = sum * length * rows[r].Scale + rows[r].Bias;
        }
        var top = z.Max();
        double total = 0;
        for (var r = 0; r < z.Length; r++) total += z[r] = Math.Exp(z[r] - top);
        for (var r = 0; r < z.Length; r++) z[r] /= total;
        return z;
    }

    /// <summary>Every word, every word with the next and the one after, and the three to five letter pieces of each word with its borders.</summary>
    private int[] Pieces(string speech)
    {
        var words = speech.Replace('\'', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
            if (words[i].All(char.IsDigit)) words[i] = "#";
        var found = new HashSet<int>();
        for (var i = 0; i < words.Length; i++)
        {
            found.Add(Slot("w:" + words[i]));
            if (i + 1 < words.Length) found.Add(Slot("b:" + words[i] + " " + words[i + 1]));
            if (i + 2 < words.Length) found.Add(Slot("s:" + words[i] + " " + words[i + 2]));
            var padded = "<" + words[i] + ">";
            for (var n = 3; n <= 5; n++)
                for (var j = 0; j + n <= padded.Length; j++) found.Add(Slot("c:" + padded.Substring(j, n)));
        }
        return [.. found];
    }

    private int Slot(string piece)
    {
        var h = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(piece)) h = (h ^ b) * 16777619u;
        return (int)((h ^ (h >> _bits)) & ((1u << _bits) - 1));
    }

    private static TextModel Open()
    {
        using var stream = typeof(TextModel).Assembly.GetManifestResourceStream("Nobetci.Core.classifier.bin") ?? throw new InvalidDataException("Sınıflayıcı dosyası derlemede yok.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new TextModel(memory.ToArray());
    }
}
