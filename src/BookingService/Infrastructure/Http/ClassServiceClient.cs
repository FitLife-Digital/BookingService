using System.Net;
using System.Net.Http.Json;
using BookingService.Application;

namespace BookingService.Infrastructure.Http;

/// <summary>
/// Henter et hold fra ClassService: GET api/classes/{id} (jf. contracts/class-service.yaml).
/// Bruges til BR03 (holdet findes), BR04 (kapacitet) og BR07 (holdet er ikke startet).
/// </summary>
public class ClassServiceClient : IClassClient
{
    private readonly HttpClient _httpClient;

    public ClassServiceClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<ClassInfo?> GetClassAsync(string classId, CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync($"api/classes/{Uri.EscapeDataString(classId)}", ct);

        // 404: holdet findes ikke. BookingManager svarer CLASS_NOT_FOUND (BR03)
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        // Andre fejl fra ClassService kastes videre
        response.EnsureSuccessStatusCode();

        var fitnessClass = await response.Content.ReadFromJsonAsync<ClassServiceResponse>(ct)
            ?? throw new InvalidOperationException("ClassService returnerede et tomt svar.");

        return new ClassInfo(
            fitnessClass.Id,
            fitnessClass.Name,
            fitnessClass.TimeSlot.Start,
            fitnessClass.TimeSlot.End,
            fitnessClass.Capacity);
    }
}

/// <summary>De felter fra ClassService' FitnessClassResponse, som BookingService bruger.</summary>
internal sealed record ClassServiceResponse(string Id, string Name, ClassServiceTimeSlot TimeSlot, int Capacity);

internal sealed record ClassServiceTimeSlot(DateTimeOffset Start, DateTimeOffset End);
