namespace CloudDms.Auth.Infrastructure.Security;

public static class AuthSessionScripts
{
    public static void Register(RedisOptions options)
    {
        options.Scripts.Add("session-block", """
            local function expiration(value)
              if type(value)~='string' or #value>40 then return nil end
              local y,m,d,h,mi,s=value:match('^(%d%d%d%d)%-(%d%d)%-(%d%d)T(%d%d):(%d%d):(%d%d)')
              if not y then return nil end
              local suffix=value:sub(20)
              if suffix~='Z' and suffix~='+00:00' and not suffix:match('^%.%d+Z$') and not suffix:match('^%.%d+%+00:00$') then return nil end
              y=tonumber(y); m=tonumber(m); d=tonumber(d); h=tonumber(h); mi=tonumber(mi); s=tonumber(s)
              if y<1970 or y>9999 or m<1 or m>12 or d<1 or h>23 or mi>59 or s>59 then return nil end
              local length={31,28,31,30,31,30,31,31,30,31,30,31}
              if y%4==0 and (y%100~=0 or y%400==0) then length[2]=29 end
              if d>length[m] then return nil end
              if m<=2 then y=y-1 end
              local era=math.floor(y/400); local yy=y-era*400
              local shifted=m+9; if m>2 then shifted=m-3 end
              local days=era*146097+yy*365+math.floor(yy/4)-math.floor(yy/100)+math.floor((153*shifted+2)/5)+d-1-719468
              local fraction=suffix:match('^%.(%d+)'); local subsecond=0
              if fraction then subsecond=tonumber('0.'..fraction) end
              return days*86400+h*3600+mi*60+s+subsecond
            end
            local metaRaw=redis.call('GET','security:meta'); if not metaRaw then return 'unavailable' end
            local metaOk,meta=pcall(cjson.decode,metaRaw)
            if not metaOk or meta.state~='ready' or type(meta.generation)~='string' then return 'unavailable' end
            local raw=redis.call('GET',KEYS[1]); local current=nil
            local expected=tonumber(ARGV[3]); local isNew=false; local expired=false; local wasActive=false
            if raw then
              if #raw>4096 then return 'unavailable' end
              local ok,value=pcall(cjson.decode,raw); if not ok or type(value)~='table' then return 'unavailable' end
              current=value
              if expected==0 or current.schemaVersion~=1 or current.complete~=true or type(current.active)~='boolean'
                or current.blocked~=false or type(current.version)~='number' or current.version<1
                or current.sessionId~=ARGV[4] or type(current.userId)~='string' or #current.userId~=32
                or not current.userId:match('^[0-9a-f]+$') then return 'unavailable' end
              if expected>=0 and (current.version~=expected or current.userId~=ARGV[2]) then return 'unavailable' end
              local deadline=expiration(current.absoluteExpiresAt); if not deadline then return 'unavailable' end
              local now=redis.call('TIME'); expired=deadline<=tonumber(now[1])+tonumber(now[2])/1000000; wasActive=current.active
            else
              if expected~=0 then return 'unavailable' end
              current={schemaVersion=1,active=false,complete=false,version=0}; isNew=true
            end
            current.blocked=true; current.operationId=ARGV[1]
            redis.call('SET',KEYS[1],cjson.encode(current)); return cjson.encode({isNew=isNew,isExpired=expired,wasActive=wasActive,generation=meta.generation})
            """);
        options.Scripts.Add("session-publish", """
            local metaRaw=redis.call('GET','security:meta'); if not metaRaw then return 'unavailable' end
            local metaOk,meta=pcall(cjson.decode,metaRaw)
            if not metaOk or meta.state~='ready' or meta.generation~=ARGV[4] then return 'unavailable' end
            local raw=redis.call('GET',KEYS[1]); if not raw then return 'unavailable' end
            local ok,current=pcall(cjson.decode,raw); if not ok then return 'unavailable' end
            if current.operationId~=ARGV[1] then return 'unavailable' end
            local target=cjson.decode(ARGV[3]); local version=tonumber(ARGV[2])
            if not version or version<1 or target.version~=version or target.operationId~=ARGV[1] then return 'unavailable' end
            if current.version==version then
              if current.active==target.active and current.userId==target.userId and current.sessionId==target.sessionId
                and current.absoluteExpiresAt==target.absoluteExpiresAt and (current.sessionGeneration or 0)==(target.sessionGeneration or 0) and current.complete==true then return 'published' end
              return 'unavailable'
            end
            if current.blocked~=true or type(current.version)~='number' or current.version>=version then return 'unavailable' end
            redis.call('SET',KEYS[1],ARGV[3]); return 'published'
            """);
        options.Scripts.Add("session-confirm", """
            local metaRaw=redis.call('GET','security:meta'); if not metaRaw then return 'unavailable' end
            local metaOk,meta=pcall(cjson.decode,metaRaw)
            if not metaOk or meta.state~='ready' or meta.generation~=ARGV[4] then return 'unavailable' end
            local raw=redis.call('GET',KEYS[1]); if not raw then return 'unavailable' end
            local ok,current=pcall(cjson.decode,raw); if not ok then return 'unavailable' end
            local target=cjson.decode(ARGV[3])
            if current.operationId~=ARGV[1] or current.version~=tonumber(ARGV[2]) or current.schemaVersion~=1 or current.complete~=true
              or current.userId~=target.userId or current.sessionId~=target.sessionId or current.active~=target.active
              or current.absoluteExpiresAt~=target.absoluteExpiresAt or (current.sessionGeneration or 0)~=(target.sessionGeneration or 0) or target.blocked~=false then return 'unavailable' end
            redis.call('SET',KEYS[1],ARGV[3]); return 'confirmed'
            """);
        options.MaintenanceScripts.Add("session-reblock", """
            local metaRaw=redis.call('GET','security:meta'); if not metaRaw then return 'not-matched' end
            local metaOk,meta=pcall(cjson.decode,metaRaw); if not metaOk or meta.generation~=ARGV[3] then return 'not-matched' end
            local raw=redis.call('GET',KEYS[1]); if not raw then return 'not-matched' end
            local ok,current=pcall(cjson.decode,raw); if not ok then return 'not-matched' end
            if current.operationId~=ARGV[1] or current.version~=tonumber(ARGV[2]) then return 'not-matched' end
            current.blocked=true; redis.call('SET',KEYS[1],cjson.encode(current)); return 'blocked'
            """);
    }
}
