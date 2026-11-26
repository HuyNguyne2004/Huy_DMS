using System.Globalization;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Exceptions;
namespace CloudDms.Auth.Infrastructure.Security;
public sealed class RedisProvisioningReadiness(ISecurityRedis redis) : IProvisioningReadiness
{
    public async Task AssertReadyAsync(Guid userId, long identityVersion, CancellationToken ct)
    {
        if (await redis.ExecuteAsync("invitation-provisioning-ready", ["dms:user:" + userId.ToString("N")],
            [identityVersion.ToString(CultureInfo.InvariantCulture)], ct) != "ready") throw new SecurityUnavailableException();
    }
    public static void Register(RedisOptions options) => options.Scripts.Add("invitation-provisioning-ready", """
        local function read(key)
          local raw=redis.call('GET',key); if not raw or #raw>65536 then return nil end
          local ok,value=pcall(cjson.decode,raw); if not ok or type(value)~='table' then return nil end
          return value
        end
        local function norm(v)
          if type(v)~='string' then return '' end
          return string.lower(string.gsub(v,'-',''))
        end
        local function guid(v)
          local n=norm(v)
          return #n==32 and string.match(n,'^[0-9a-f]+$')~=nil
        end
        local function scope(key)
          local value=read('dms:scope:'..key)
          return value and (value.schemaVersion==nil or value.schemaVersion==1) and value.complete==true and value.updating==false
            and type(value.version)=='number' and value.version>=0 and value.version%1==0
        end
        local user=read(KEYS[1])
        local active=user and (user.active==true or user.isActive==true)
        local schemaOk=user and (user.schemaVersion==nil or user.schemaVersion==1)
        if not user or not schemaOk or user.complete~=true or not active
          or user.version~=tonumber(ARGV[1]) or not scope('global') then return 'unavailable' end
        if user.tenantId~=nil and user.tenantId~=cjson.null then
          if not guid(user.tenantId) or not scope('tenant:'..norm(user.tenantId)) then return 'unavailable' end
        end
        if user.departmentId~=nil and user.departmentId~=cjson.null then
          if not guid(user.departmentId) or not scope('department:'..norm(user.departmentId)) then return 'unavailable' end
        end
        return 'ready'
        """);
}
