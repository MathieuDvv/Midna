using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace Midna;

internal enum DesktopNetwork
{
    Offline, Ethernet, Wifi, Cellular, Other
}

internal static class DesktopConnectivity
{
    internal static DesktopNetwork Read()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null || profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.InternetAccess)
                return DesktopNetwork.Offline;
            if (profile.IsWlanConnectionProfile) return DesktopNetwork.Wifi;
            if (profile.IsWwanConnectionProfile) return DesktopNetwork.Cellular;
            return profile.NetworkAdapter?.IanaInterfaceType == 6 ? DesktopNetwork.Ethernet : DesktopNetwork.Other;
        }
        catch (COMException) { return DesktopNetwork.Offline; }
    }
}
