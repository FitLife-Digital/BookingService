using System.Net;
using System.Net.Http.Json;
using BookingService.Application;

namespace BookingService.Infrastructure.Http;

/// <summary>
/// Henter et medlemskab fra MemberService: GET api/members/{id}/membership (jf. contracts/member-service.yaml).
/// Bruges til BR02 (kun medlemmer med aktivt medlemskab kan booke).
/// </summary>
public class MemberServiceClient : IMemberClient
{
    private readonly HttpClient _httpClient;

    public MemberServiceClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<MembershipInfo?> GetMembershipAsync(string memberId, CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync($"api/members/{Uri.EscapeDataString(memberId)}/membership", ct);

        // 404: medlemmet findes ikke. BookingManager svarer MEMBERSHIP_INACTIVE (BR02)
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        // Andre fejl fra MemberService kastes videre
        response.EnsureSuccessStatusCode();

        var membership = await response.Content.ReadFromJsonAsync<MemberServiceMembershipResponse>(ct)
            ?? throw new InvalidOperationException("MemberService returnerede et tomt svar.");

        return new MembershipInfo(membership.MemberId, membership.IsActive);
    }
}

/// <summary>De felter fra MemberService' membership-svar, som BookingService bruger.</summary>
internal sealed record MemberServiceMembershipResponse(string MemberId, bool IsActive);
