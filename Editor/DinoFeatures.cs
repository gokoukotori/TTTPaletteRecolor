using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEditor.PackageManager;
using UnityEngine;

namespace TTTPaletteRecolor.Editor
{
    internal static class DinoFeatures
    {
        private const int ViewSize = 512;
        private const string Model = "Library/PaletteRecolor/DinoV3/model.onnx";

        internal static void CheckModel()
        {
            if (!File.Exists(Model) || !File.Exists(Model + "_data"))
                throw new FileNotFoundException("Library/PaletteRecolor/DinoV3 に model.onnx と model.onnx_data を配置してください。");
        }

        internal static Task<float[]> Extract(MultiLayerImageCanvas canvas, Texture2D input, Color32[] pixels,
            PalettePartMask parts, CancellationToken cancellation)
        {
            var package = PackageInfo.FindForAssembly(typeof(DinoFeatures).Assembly);
            var script = Path.Combine(package.resolvedPath, "Editor", "DinoFeatures.py");
            var start = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = $"-I -B \"{script}\" \"{Path.GetFullPath(Model)}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var rgba = input.GetRawTextureData();
            var views = PaletteMeshViews.Capture(canvas, input.width, input.height, ViewSize, pixels).ToArray();
            if (views.Length == 0)
                throw new InvalidOperationException("対象のメッシュが見つかりません。");
            return Task.Run(() => Run(start, rgba, parts, views, cancellation), cancellation);
        }

        private static float[] Run(ProcessStartInfo start, byte[] rgba, PalettePartMask parts,
            int[][] views, CancellationToken cancellation)
        {
            using var process = new Process { StartInfo = start };
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("python を起動できません。Python 3 と PATH の設定を確認してください。");
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            using var registration = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { } // Exited after HasExited.
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            });
            var errors = process.StandardError.ReadToEndAsync();
            using var output = new MemoryStream();
            var read = process.StandardOutput.BaseStream.CopyToAsync(output);
            try
            {
                using var writer = new BinaryWriter(process.StandardInput.BaseStream);
                writer.Write(ViewSize);
                writer.Write(parts.Map.Length);
                writer.Write(parts.Count);
                writer.Write(views.Length);
                writer.Write(rgba);
                var buffer = new byte[Math.Max(parts.Map.Length, ViewSize * ViewSize) * sizeof(int)];
                WriteMap(parts.Map);
                foreach (var view in views) WriteMap(view);

                void WriteMap(int[] map)
                {
                    int bytes = map.Length * sizeof(int);
                    Buffer.BlockCopy(map, 0, buffer, 0, bytes);
                    writer.Write(buffer, 0, bytes);
                }
            }
            catch (IOException) when (process.HasExited || timeout.IsCancellationRequested)
            {
                // An early Python failure closes stdin. Report its diagnostic below.
            }
            process.WaitForExit();
            read.GetAwaiter().GetResult();
            string error = errors.GetAwaiter().GetResult().Trim();
            cancellation.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested) throw new TimeoutException("推論がタイムアウトしました。");
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error.Length == 0 ? $"Python の終了コード {process.ExitCode}" :
                    error.Substring(error.LastIndexOf('\n') + 1));
            int length = checked((int)output.Length);
            if (length % sizeof(float) != 0) throw new InvalidDataException("特徴量が破損しています。");
            var features = new float[length / sizeof(float)];
            Buffer.BlockCopy(output.GetBuffer(), 0, features, 0, length);
            return features;
        }
    }
}
