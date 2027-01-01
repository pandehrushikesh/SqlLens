using System.Net.Http.Json;

/// <summary>Frees a model's RAM in Ollama. P4: with 7B loaded, SQL Server was left with 8 MB of query memory.</summary>
internal static class ModelControl
{
    public static async Task UnloadAsync(string ollamaUrl, string model)
    {
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromSeconds(30) };
            (await http.PostAsJsonAsync("/api/generate", new { model, keep_alive = 0 })).EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"-- could not unload {model}: {ex.Message}");
        }
    }
}
