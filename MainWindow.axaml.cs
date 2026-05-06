using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ImageUpscaler;

public partial class MainWindow : Window
{
    // Impedir execução paralela
    private bool _isRunning;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OnBrowseInput(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Selecionar Imagem de Entrada",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Imagens")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"],
                    MimeTypes = ["image/*"]
                }
            ]
        });

        if (files.Count > 0)
            SetInputPath(files[0].TryGetLocalPath()!);
    }

    private async void OnBrowseOutput(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Salvar Imagem Upscalada",
            SuggestedFileName = "output.png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG") { Patterns = ["*.png"] },
                new FilePickerFileType("JPEG") { Patterns = ["*.jpg"] }
            ]
        });

        if (file is not null)
            OutputPathBox.Text = file.TryGetLocalPath()!;
    }

    private void SetInputPath(string path)
    {
        InputPathBox.Text = path;

        if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
        {
            var dir  = Path.GetDirectoryName(path)!;
            var name = Path.GetFileNameWithoutExtension(path);
            OutputPathBox.Text = Path.Combine(dir, $"{name}_upscaled.png");
        }
    }

    // Valida extensão por string matching
    private static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";
    }

    private string GetSelectedTag(ComboBox combo)
    {
        return (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "0";
    }

    private void AppendLog(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LogBox.Text += Environment.NewLine + text;
            LogScroll.ScrollToEnd();
        });
    }

    private void SetStatus(string text, bool isError = false)
    {
        Dispatcher.UIThread.Post(() =>
        {
            StatusLabel.Text = text;
            StatusLabel.Foreground = isError
                ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#cf6679"))
                : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#888888"));
        });
    }

    private void SetProgress(double value, bool indeterminate = false)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ProgressBar.IsIndeterminate = indeterminate;
            ProgressBar.Value = value;
        });
    }

    private void SetRunning(bool running)
    {
        _isRunning = running;
        Dispatcher.UIThread.Post(() =>
        {
            UpscaleButton.IsEnabled = !running;
            BrowseInputButton.IsEnabled = !running;
            BrowseOutputButton.IsEnabled = !running;
            UpscaleButton.Content = running ? "Processando..." : "Upscale";
        });
    }

    private async void OnStartUpscale(object? sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        var inputPath = InputPathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            AppendLog("[erro] Selecione uma imagem de entrada valida.");
            SetStatus("Erro: caminho invalido", isError: true);
            return;
        }

        var outputPath = OutputPathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var dir  = Path.GetDirectoryName(inputPath)!;
            var name = Path.GetFileNameWithoutExtension(inputPath);
            outputPath = Path.Combine(dir, $"{name}_upscaled.png");
            OutputPathBox.Text = outputPath;
        }

        // Verifica se o binario esta disponivel no PATH antes de tentar executar
        var waifu2xPath = await FindExecutableAsync("waifu2x-ncnn-vulkan");
        if (waifu2xPath is null)
        {
            AppendLog("[erro] waifu2x-ncnn-vulkan nao encontrado.");
            SetStatus("Erro: waifu2x nao instalado", isError: true);
            return;
        }

        var scale = GetSelectedTag(ScaleCombo);
        var noise = GetSelectedTag(NoiseCombo);
        var tile  = GetSelectedTag(TileCombo);

        SetRunning(true);
        SetProgress(0, indeterminate: true);
        LogBox.Text = "[info] Iniciando upscale...";
        AppendLog($"       entrada : {inputPath}");
        AppendLog($"       saida   : {outputPath}");
        AppendLog($"       escala  : {scale}x  |  ruido: {noise}  |  tile: {tile}");

        try
        {
            await Task.Run(() => RunWaifu2x(waifu2xPath, inputPath, outputPath, scale, noise, tile));

            if (File.Exists(outputPath))
            {
                AppendLog("[ok] Upscale concluido com sucesso.");
                SetStatus($"Concluido -> {Path.GetFileName(outputPath)}");
                SetProgress(100);
                ShowPreview(outputPath);
            }
            else
            {
                AppendLog("[erro] Arquivo de saida nao foi gerado.");
                SetStatus("Falhou", isError: true);
                SetProgress(0);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[erro] {ex.Message}");
            SetStatus("Erro durante execucao", isError: true);
            SetProgress(0);
        }
        finally
        {
            SetRunning(false);
            SetProgress(100, indeterminate: false);
        }
    }

    private void RunWaifu2x(string exe, string input, string output, string scale, string noise, string tile)
    {
        var args = $"-i \"{input}\" -o \"{output}\" -s {scale} -n {noise} -t {tile}";
        AppendLog($"$ waifu2x-ncnn-vulkan {args}");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            AppendLog(e.Data);
        };

        // waifu2x-ncnn-vulkan emite o progresso em stderr
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            AppendLog(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        if (process.ExitCode != 0)
            throw new Exception($"waifu2x encerrou com erro {process.ExitCode}");
    }

    private void ShowPreview(string imagePath)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var bmp = new Bitmap(imagePath);
                PreviewImage.Source = bmp;
                PreviewImage.IsVisible = true;
                PreviewHint.IsVisible = false;
            }
            catch
            {
            }
        });
    }

    private static async Task<string?> FindExecutableAsync(string name)
    {
        try
        {
            using var which = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "which",
                    Arguments = name,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            which.Start();
            var path = (await which.StandardOutput.ReadToEndAsync()).Trim();
            await which.WaitForExitAsync();
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch
        {
            return null;
        }
    }
}