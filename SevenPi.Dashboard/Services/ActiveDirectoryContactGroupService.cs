using System.DirectoryServices.Protocols;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard.Services;

public sealed class ActiveDirectoryContactGroupService
{
    private const uint DirectoryServiceRequired = 0x00000010;

    /// <summary>
    /// Only groups whose Notes field (the AD "info" attribute) contains this word are shown in Messenger.
    /// </summary>
    private const string MessengerTag = "Messenger";

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> LoadGroupsByEmailAsync(
        IReadOnlyCollection<ChatUser> contacts,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => LoadGroupsByEmail(contacts, cancellationToken), cancellationToken);

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> LoadGroupsByEmail(
        IReadOnlyCollection<ChatUser> contacts,
        CancellationToken cancellationToken)
    {
        var domainName = Environment.GetEnvironmentVariable("USERDNSDOMAIN");
        if (string.IsNullOrWhiteSpace(domainName))
        {
            throw new InvalidOperationException("This Windows session is not signed in to an Active Directory domain.");
        }

        var controller = LocateDomainController(domainName);
        using var connection = new LdapConnection(
            new LdapDirectoryIdentifier(controller, 389, fullyQualifiedDnsHostName: false, connectionless: false),
            CredentialCache.DefaultNetworkCredentials,
            AuthType.Negotiate)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        connection.SessionOptions.ProtocolVersion = 3;
        connection.SessionOptions.Signing = true;
        connection.SessionOptions.Sealing = true;
        connection.Bind();
        cancellationToken.ThrowIfCancellationRequested();

        var rootResponse = (SearchResponse)connection.SendRequest(
            new SearchRequest(string.Empty, "(objectClass=*)", SearchScope.Base, "defaultNamingContext"));
        var baseDn = rootResponse.Entries.Count == 0
            ? string.Empty
            : ReadAttribute(rootResponse.Entries[0], "defaultNamingContext");
        if (string.IsNullOrWhiteSpace(baseDn))
        {
            throw new InvalidOperationException("Active Directory did not return its directory search root.");
        }

        var messengerGroups = LoadMessengerGroupDns(connection, baseDn, cancellationToken);

        var requestedEmails = contacts
            .Select(contact => contact.EmailAddress.Trim())
            .Where(email => email.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groupsByEmail = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var page = new PageResultRequestControl(500);
        var search = new SearchRequest(
            baseDn,
            "(&(objectCategory=person)(objectClass=user)(mail=*))",
            SearchScope.Subtree,
            "mail",
            "memberOf",
            "userAccountControl");
        search.Controls.Add(page);

        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = (SearchResponse)connection.SendRequest(search);
            foreach (SearchResultEntry entry in response.Entries)
            {
                var email = ReadAttribute(entry, "mail").Trim();
                if (email.Length == 0 || !requestedEmails.Contains(email))
                {
                    continue;
                }

                if (int.TryParse(ReadAttribute(entry, "userAccountControl"), out var flags) && (flags & 0x2) != 0)
                {
                    continue;
                }

                if (!groupsByEmail.TryGetValue(email, out var groups))
                {
                    groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    groupsByEmail[email] = groups;
                }

                if (!entry.Attributes.Contains("memberOf"))
                {
                    continue;
                }

                foreach (var groupDn in entry.Attributes["memberOf"]!.GetValues(typeof(string)).Cast<string>())
                {
                    if (!messengerGroups.Contains(groupDn))
                    {
                        continue;
                    }

                    var groupName = ExtractCommonName(groupDn);
                    if (!string.IsNullOrWhiteSpace(groupName))
                    {
                        groups.Add(groupName);
                    }
                }
            }

            var nextPage = response.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
            page.Cookie = nextPage?.Cookie ?? Array.Empty<byte>();
        }
        while (page.Cookie.Length > 0);

        return groupsByEmail.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)entry.Value.OrderBy(group => group, StringComparer.OrdinalIgnoreCase).ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Distinguished names of the groups marked for Messenger in their Notes.</summary>
    private static HashSet<string> LoadMessengerGroupDns(LdapConnection connection, string baseDn, CancellationToken cancellationToken)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var page = new PageResultRequestControl(500);
        var search = new SearchRequest(
            baseDn,
            "(&(objectCategory=group)(info=*" + MessengerTag + "*))",
            SearchScope.Subtree,
            "distinguishedName");
        search.Controls.Add(page);

        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = (SearchResponse)connection.SendRequest(search);
            foreach (SearchResultEntry entry in response.Entries)
            {
                groups.Add(entry.DistinguishedName);
            }

            var nextPage = response.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
            page.Cookie = nextPage?.Cookie ?? Array.Empty<byte>();
        }
        while (page.Cookie.Length > 0);

        return groups;
    }

    private static string LocateDomainController(string domainName)
    {
        var status = DsGetDcName(null, domainName, IntPtr.Zero, null, DirectoryServiceRequired, out var infoPointer);
        if (status != 0 || infoPointer == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Could not locate a domain controller for {domainName} (Windows error {status}).");
        }

        try
        {
            var info = Marshal.PtrToStructure<DomainControllerInfo>(infoPointer);
            return (info.DomainControllerName ?? string.Empty).TrimStart('\\');
        }
        finally
        {
            NetApiBufferFree(infoPointer);
        }
    }

    private static string ReadAttribute(SearchResultEntry entry, string name)
    {
        if (!entry.Attributes.Contains(name) || entry.Attributes[name]!.Count == 0)
        {
            return string.Empty;
        }

        return entry.Attributes[name]![0]?.ToString() ?? string.Empty;
    }

    private static string ExtractCommonName(string distinguishedName)
    {
        if (!distinguishedName.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (var index = 3; index < distinguishedName.Length; index++)
        {
            var character = distinguishedName[index];
            if (character == ',')
            {
                break;
            }

            if (character == '\\' && index + 1 < distinguishedName.Length)
            {
                if (index + 2 < distinguishedName.Length
                    && byte.TryParse(distinguishedName.AsSpan(index + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var hex))
                {
                    builder.Append((char)hex);
                    index += 2;
                    continue;
                }

                builder.Append(distinguishedName[++index]);
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    [DllImport("netapi32.dll", EntryPoint = "DsGetDcNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DsGetDcName(
        string? computerName,
        string? domainName,
        IntPtr domainGuid,
        string? siteName,
        uint flags,
        out IntPtr domainControllerInfo);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DomainControllerInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? DomainControllerName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DomainControllerAddress;
        public uint DomainControllerAddressType;
        public Guid DomainGuid;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DomainName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DnsForestName;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DcSiteName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ClientSiteName;
    }
}
