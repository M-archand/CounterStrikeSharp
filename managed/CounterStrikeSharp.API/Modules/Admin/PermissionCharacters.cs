using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace CounterStrikeSharp.API.Modules.Admin
{
    public class PermissionCharacters
    {
        // Example: "#css/admin"
        public const char GroupPermissionChar = '#';
        // Example: "@css/manipulate_players"
        public const char UserPermissionChar = '@';

        // Attributes and JSON files can contain null.
        internal static bool IsGroup(string? permission) => permission != null && permission.StartsWith(GroupPermissionChar);

        internal static bool IsUserFlag(string? permission) =>
            permission != null && permission.StartsWith(UserPermissionChar) && permission.Contains('/');

        internal static void LogInvalid(ILogger logger, string command, IEnumerable<string?>? permissions)
        {
            foreach (var permission in permissions ?? [])
            {
                if (IsGroup(permission) || IsUserFlag(permission)) continue;
                logger.LogWarning("Command {Command} requires the invalid permission \"{Permission}\". No admin can have it. Use \"@domain/flag\" or \"#group\".",
                    command, permission);
            }
        }
    }
}
