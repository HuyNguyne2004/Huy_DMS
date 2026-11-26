namespace CloudDms.Auth.Infrastructure.Security;
public static class AuthIdentityScripts
{
    public static void Register(RedisOptions options)
    {
        options.Scripts.Add("identity-read", """
            local raw=redis.call('GET',KEYS[1]); if not raw or #raw>4096 then return '{}' end
            local ok,value=pcall(cjson.decode,raw)
            if not ok or type(value)~='table' or value.schemaVersion~=1 or value.complete~=true or value.blocked==true
              or (value.userId~=ARGV[1] and (not ARGV[2] or value.userId~=ARGV[2])) or type(value.active)~='boolean' or type(value.ready)~='boolean'
              or type(value.identityVersion)~='number' or value.identityVersion<1 or value.identityVersion%1~=0 then return '{}' end
            return raw
            """);
        options.Scripts.Add("identity-block", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or meta.schemaVersion~=1 or meta.state~='ready' or type(meta.generation)~='string' then return '{}' end
            local expected=tonumber(ARGV[3]); local raw=redis.call('GET',KEYS[1]); local current=nil
            if raw and #raw>4096 then return '{}' end
            if raw then
              local valid,value=pcall(cjson.decode,raw); if not valid or value.schemaVersion~=1 or value.userId~=ARGV[1]
                or type(value.identityVersion)~='number' or type(value.active)~='boolean' or type(value.ready)~='boolean' then return '{}' end
              current=value
              if value.blocked==true then
                if ARGV[4]=='' or value.operationId~=ARGV[4] or value.identityVersion>expected then return '{}' end
              elseif value.complete~=true or value.identityVersion~=expected then return '{}' end
            else
              if expected~=0 or ARGV[4]~='' then return '{}' end
              current={schemaVersion=1,userId=ARGV[1],active=false,ready=false,identityVersion=0,complete=false}
            end
            current.ready=false; current.blocked=true; current.operationId=ARGV[2]; current.identityVersion=expected
            redis.call('SET',KEYS[1],cjson.encode(current)); return cjson.encode({generation=meta.generation})
            """);
        options.Scripts.Add("identity-project", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or meta.state~='ready' or meta.generation~=ARGV[3] then return 'unavailable' end
            local valid,current=pcall(cjson.decode,redis.call('GET',KEYS[1]) or '')
            local good,target=pcall(cjson.decode,ARGV[2])
            if not valid or not good or current.blocked~=true or current.operationId~=ARGV[1] or target.userId~=current.userId
                or current.identityVersion>target.identityVersion or target.blocked~=true or target.ready~=false then return 'unavailable' end
            redis.call('SET',KEYS[1],ARGV[2]); return 'published'
            """);
        options.Scripts.Add("identity-confirm", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or meta.state~='ready' or meta.generation~=ARGV[3] then return 'unavailable' end
            local valid,current=pcall(cjson.decode,redis.call('GET',KEYS[1]) or '')
            local good,target=pcall(cjson.decode,ARGV[2])
            if not valid or not good or current.operationId~=ARGV[1] or current.userId~=target.userId or current.identityVersion~=target.identityVersion
                or current.active~=target.active or (current.sessionGeneration or 0)~=(target.sessionGeneration or 0) or current.complete~=true or target.blocked~=false then return 'unavailable' end
            redis.call('SET',KEYS[1],ARGV[2]); return 'confirmed'
            """);
        options.Scripts.Add("identity-verify-current", """
            local ok,current=pcall(cjson.decode,redis.call('GET',KEYS[1]) or '')
            local good,target=pcall(cjson.decode,ARGV[1])
            if not ok or not good or current.complete~=true or current.blocked==true or current.userId~=target.userId
                or current.identityVersion~=target.identityVersion or current.active~=target.active or current.ready~=target.ready
                or (current.sessionGeneration or 0)~=(target.sessionGeneration or 0) then return 'unavailable' end
            return 'verified'
            """);
        options.MaintenanceScripts.Add("identity-reblock", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or meta.generation~=ARGV[3] then return 'stale' end
            local valid,current=pcall(cjson.decode,redis.call('GET',KEYS[1]) or '')
            if not valid or current.operationId~=ARGV[1] or current.identityVersion~=tonumber(ARGV[2]) then return 'stale' end
            current.blocked=true; current.ready=false; redis.call('SET',KEYS[1],cjson.encode(current)); return 'blocked'
            """);
    }
}
