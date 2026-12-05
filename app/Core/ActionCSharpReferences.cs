using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;

namespace Clockwork.Core;

internal static class ActionCSharpReferences
{
    internal static readonly Lazy<MetadataReference[]> Loaded = new(Create);
    private static unsafe MetadataReference[] Create()
    {
        // Loaded metadata remains available when portable single-file bundles have no Assembly.Location.
        var assemblies = new[] { typeof(object).Assembly, typeof(ActionExpression).Assembly,
            typeof(Enumerable).Assembly, typeof(System.Text.RegularExpressions.Regex).Assembly, typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly,
            typeof(Newtonsoft.Json.JsonConvert).Assembly, typeof(System.Numerics.BigInteger).Assembly, typeof(System.Windows.Media.Imaging.BitmapSource).Assembly,
            typeof(System.Data.DataTable).Assembly, typeof(System.Data.DataTableExtensions).Assembly, typeof(System.Xml.Serialization.IXmlSerializable).Assembly,
            typeof(NAudio.CoreAudioApi.MMDevice).Assembly, typeof(NAudio.Wave.WaveFormat).Assembly,
            typeof(System.Windows.Threading.DispatcherObject).Assembly, typeof(System.Drawing.Image).Assembly, typeof(System.Drawing.Color).Assembly,
            typeof(System.Text.Json.JsonDocument).Assembly, typeof(System.Diagnostics.Process).Assembly, typeof(System.Net.Http.HttpClient).Assembly,
            typeof(System.Threading.Thread).Assembly, typeof(System.Console).Assembly };
        var facades = new[] { "System.Runtime", "System.Collections", "System.Linq.Expressions", "System.Runtime.Extensions",
            "System.ObjectModel", "System.Private.Uri", "System.ComponentModel.TypeConverter", "System.ComponentModel.Primitives", "System.Threading", "System.IO.FileSystem" }.Select(Assembly.Load);
        return assemblies.Concat(facades).Distinct().Select(assembly =>
        {
            if (!assembly.TryGetRawMetadata(out byte* metadata, out int length)) throw new InvalidOperationException(assembly.FullName);
            return (MetadataReference)AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((nint)metadata, length)).GetReference();
        }).ToArray();
    }
}
