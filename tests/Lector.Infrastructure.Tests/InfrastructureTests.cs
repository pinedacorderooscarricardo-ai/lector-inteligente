using System.IO.Compression;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class InfrastructureTests
{
    [Fact]
    public void Settings_RoundTrip()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        store.SetSetting("Velocidad", 1.5);
        Assert.Equal(1.5, store.GetSetting<double>("Velocidad"));
    }

    [Fact]
    public void Documents_AreSavedAndListed()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        store.SaveDocument("C:/docs/ejemplo.txt", "ejemplo.txt", 42);
        var documents = store.GetDocuments();
        var found = Assert.Single(documents);
        Assert.Equal("ejemplo.txt", found.Title);
        Assert.Equal(42, found.LastPosition);
    }

    [Fact]
    public void Profiles_AreSavedAndListed()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        store.SaveProfile(new VoiceProfile("v1", "Principal", "es-ES", "local", 1.0, 0.8, 1.0));
        var profile = Assert.Single(store.GetProfiles());
        Assert.Equal("Principal", profile.Name);
    }

    [Fact]
    public async Task DocumentImporter_ImportsPlainText()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "Hola mundo");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola mundo", document.Content);
            Assert.False(document.IsCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DocumentImporter_DetectsCode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.py");
        File.WriteAllText(path, "x = 1");
        try
        {
            Assert.True((await DocumentImporter.ImportAsync(path)).IsCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task VoiceManager_RejectsRemoteVoicesAsDefault()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("remote", requiresInternet: true, isOfflineVoice: false));

        var voices = await manager.GetVoicesAsync();
        Assert.False(voices[0].IsAvailableOffline);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SelectDefaultAsync("v-remota"));
    }

    [Fact]
    public async Task DocumentImporter_ExtractsRtfText()
    {
        var path = TempFile(".rtf", @"{\rtf1\ansi\deff0 Hola RTF\par Segunda línea}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola RTF", document.Content);
            Assert.Contains("Segunda línea", document.Content);
            Assert.DoesNotContain(@"\rtf", document.Content);
            Assert.Equal("rtf", document.Format);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsDocxText()
    {
        var path = TempFile(".docx");
        try
        {
            CreateZip(path, ("word/document.xml",
                """<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hola DOCX</w:t></w:r></w:p></w:body></w:document>"""));

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola DOCX", document.Content.Trim());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsEpubTextInSpineOrder()
    {
        var path = TempFile(".epub");
        try
        {
            CreateZip(path,
                ("META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
                ("OEBPS/content.opf", """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><manifest><item id="c1" href="cap1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>"""),
                ("OEBPS/cap1.xhtml", """<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>Hola EPUB</p></body></html>"""));

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola EPUB", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsSimplePdfText()
    {
        var path = TempFile(".pdf");
        try
        {
            const string pdf = "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n" +
                               "2 0 obj << /Length 48 >> stream\n" +
                               "BT /F1 12 Tf 72 720 Td (Hola PDF) Tj ET\n" +
                               "endstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola PDF", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_DoesNotModifyOriginalFile()
    {
        var path = TempFile(".txt", "contenido original");
        try
        {
            await DocumentImporter.ImportAsync(path);
            Assert.Equal("contenido original", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VoiceManager_MarksOfflineOnlyAfterSuccessfulSynthesis()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);

        manager.RegisterEngine(new FakeEngine("remote", requiresInternet: true, isOfflineVoice: true, works: true));
        manager.RegisterEngine(new FakeEngine("broken", requiresInternet: false, isOfflineVoice: true, works: false));
        manager.RegisterEngine(new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true));

        var voices = await manager.GetVoicesAsync();
        Assert.False(voices.First(v => v.EngineId == "remote").IsAvailableOffline);
        Assert.False(voices.First(v => v.EngineId == "broken").IsAvailableOffline);
        Assert.True(voices.First(v => v.EngineId == "local").IsAvailableOffline);
    }

    [Fact]
    public async Task VoiceManager_ProbeRestoresPreviousVoice()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true);
        manager.RegisterEngine(engine);
        await engine.SelectVoiceAsync("voz-del-usuario");

        var voices = await manager.GetVoicesAsync();

        Assert.True(Assert.Single(voices).IsAvailableOffline);
        Assert.Equal("voz-del-usuario", engine.CurrentVoiceId);
        Assert.Contains("voz-del-usuario", engine.SelectedVoices);
    }

    [Fact]
    public async Task VoiceManager_DirectOfflineCheckRestoresPreviousVoice()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true);
        manager.RegisterEngine(engine);
        await engine.SelectVoiceAsync("voz-del-usuario");

        var voice = new SpeechVoice("otra", "Otra", "es-ES", "Otra voz", true, EngineId: "local");
        var verified = await manager.IsAvailableOfflineAsync(voice, engine);

        Assert.True(verified);
        Assert.Equal("voz-del-usuario", engine.CurrentVoiceId);
    }

    [Fact]
    public async Task VoiceManager_DeduplicatesAndSurvivesEngineFailure()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);
        manager.RegisterEngine(new FakeEngine("roto", false, true, duplicateVoice: true,
            failEnumeration: true));
        manager.RegisterEngine(new FakeEngine("local", false, true, duplicateVoice: true));

        var voices = await manager.GetVoicesAsync();

        Assert.Single(voices);
        Assert.Contains(errors, m => m.Contains("roto", StringComparison.Ordinal));
    }

    [Fact]
    public void VoiceManager_ActiveProfileRoundTrip()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.SaveProfile(new VoiceProfile("p1", "Principal", "es-ES", "local", 1.2, 0.7, 1.1));
        manager.ApplyProfile(manager.GetProfiles().Single());

        Assert.Equal("p1", manager.GetActiveProfile()?.Id);
        Assert.Equal("es-ES", manager.DefaultVoiceId);
    }

    private static string TempFile(string extension, string? content = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}{extension}");
        if (content is not null)
            File.WriteAllText(path, content);
        return path;
    }

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

#pragma warning disable CS0067 // eventos exigidos por ISpeechEngine y no consumidos en la prueba
    private sealed class FakeEngine : ISpeechEngine
    {
        private readonly bool _isOfflineVoice;
        private readonly bool _works;
        private readonly bool _duplicateVoice;
        private readonly bool _failEnumeration;
        public FakeEngine(string id, bool requiresInternet, bool isOfflineVoice, bool works = true,
            bool duplicateVoice = false, bool failEnumeration = false)
        {
            Id = id;
            RequiresInternet = requiresInternet;
            _isOfflineVoice = isOfflineVoice;
            _works = works;
            _duplicateVoice = duplicateVoice;
            _failEnumeration = failEnumeration;
        }
        public string Id { get; }
        public string DisplayName => Id;
        public bool RequiresInternet { get; }
        public string? CurrentVoiceId { get; private set; }
        public List<string> SelectedVoices { get; } = new();

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
        {
            if (_failEnumeration)
                throw new InvalidOperationException("El motor no se pudo inicializar.");
            var voice = new SpeechVoice($"v-{Id}", "Voz", "es-ES", "Voz de prueba", _isOfflineVoice, EngineId: Id);
            return Task.FromResult<IReadOnlyList<SpeechVoice>>(
                _duplicateVoice ? new[] { voice, voice } : new[] { voice });
        }

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            CurrentVoiceId = voiceId;
            SelectedVoices.Add(voiceId);
            return Task.CompletedTask;
        }
        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(_works ? new byte[] { 1, 2, 3 } : Array.Empty<byte>()));
        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
