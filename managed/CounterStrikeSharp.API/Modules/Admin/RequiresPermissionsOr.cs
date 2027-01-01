using CounterStrikeSharp.API.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API.Modules.Entities;

namespace CounterStrikeSharp.API.Modules.Admin
{
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
    public class RequiresPermissionsOr : BaseRequiresPermissions
    {
        public RequiresPermissionsOr(params string[] permissions) : base(permissions) { }

        public override bool CanExecuteCommand(CCSPlayerController? caller)
        {
            if (caller == null) return true;
            if (AdminManager.PlayerHasCommandOverride(caller, Command))
            {
                return AdminManager.GetPlayerCommandOverrideState(caller, Command);
            }
            if (!base.CanExecuteCommand(caller)) return false;

            var adminData = AdminManager.GetPlayerAdminData(caller.AuthorizedSteamID);
            if (adminData == null) return false;

            return HasAnyPermission(adminData);
        }

        // Separate from CanExecuteCommand so that unit tests can call it without a player.
        internal bool HasAnyPermission(AdminData adminData)
        {
            // A root flag accepts every listed flag and group of its domain.
            foreach (var domain in adminData.GetFlagDomains().Where(adminData.DomainHasRootFlag))
            {
                var userPrefix = $"{PermissionCharacters.UserPermissionChar}{domain}/";
                var groupPrefix = $"{PermissionCharacters.GroupPermissionChar}{domain}/";
                if (Permissions.Any(perm => perm.StartsWith(userPrefix, StringComparison.Ordinal)
                                            || perm.StartsWith(groupPrefix, StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            var groupPermissions = Permissions.Where(perm => perm.StartsWith(PermissionCharacters.GroupPermissionChar));
            var userPermissions = Permissions.Where(perm => perm.StartsWith(PermissionCharacters.UserPermissionChar));
            return (groupPermissions.Intersect(adminData.Groups).Count() + userPermissions.Intersect(adminData.GetAllFlags()).Count()) > 0;
        }
    }
}
