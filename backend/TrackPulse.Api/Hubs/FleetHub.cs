using Microsoft.AspNetCore.SignalR;

namespace TrackPulse.Api.Hubs;

public class FleetHub : Hub
{
    public override Task OnConnectedAsync()
    {
        return base.OnConnectedAsync();
    }
}