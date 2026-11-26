namespace CloudDms.Auth.Infrastructure.Security;

public static class AuthRecoveryScripts
{
    public static void Register(RedisOptions options)
    {
        options.MaintenanceScripts.Add("auth-recovery-read", "return redis.call('GET', KEYS[1]) or 'null'");
        // Một follower đã freeze DB chỉ đóng đúng metadata ready đã quan sát; coordinator sẽ rebuild.
        options.MaintenanceScripts.Add("auth-recovery-close-existing", """
            local raw=redis.call('GET','security:meta')
            if raw~=ARGV[1] or redis.call('EXISTS','auth:recovery:lease')~=0 then return 'stale' end
            local ok,meta=pcall(cjson.decode,raw or '')
            if not ok or meta.schemaVersion~=1 or meta.state~='ready' or meta.generation~=ARGV[2] or meta.serverRunId~=ARGV[3] then return 'stale' end
            meta.state='closed'; redis.call('SET','security:meta',cjson.encode(meta)); return 'closed'
            """);
        options.MaintenanceScripts.Add("auth-recovery-read-batch", """
            if #KEYS>32 then return 'invalid' end
            local values={}; local bytes=0; for _,key in ipairs(KEYS) do local value=redis.call('GET',key)
              if value then bytes=bytes+#value; if bytes>2097152 then return 'invalid' end end
              values[#values+1]=value or cjson.null end
            return cjson.encode(values)
            """);
        options.MaintenanceScripts.Add("auth-recovery-stage", """
            if #ARGV[1]>2097152 then return 'invalid' end
            local ok,entries=pcall(cjson.decode,ARGV[1]); if not ok or type(entries)~='table' or #entries>32 or ARGV[1]:sub(1,1)~='[' then return 'invalid' end
            redis.call('SET',KEYS[1],ARGV[1],'PX',300000); return 'staged'
            """);
        options.MaintenanceScripts.Add("auth-recovery-publish", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or meta.schemaVersion~=1 or meta.state~='closed' or meta.generation~=ARGV[1] or meta.serverRunId~=ARGV[2] then return 'stale' end
            local raw=redis.call('GET',KEYS[1]); if not raw or #raw>2097152 then return 'invalid' end
            local valid,entries=pcall(cjson.decode,raw); if not valid or #entries>32 then return 'invalid' end
            for _,entry in ipairs(entries) do
              if type(entry.key)~='string' or (not entry.key:match('^auth:identity:[0-9a-f]+$') and not entry.key:match('^auth:session:[0-9a-f]+$'))
                or #entry.key-(entry.key:find(':',6))~=32 or (entry.value~=cjson.null and type(entry.value)~='string') then return 'invalid' end
            end
            for _,entry in ipairs(entries) do if entry.value==cjson.null then redis.call('DEL',entry.key) else redis.call('SET',entry.key,entry.value) end end
            redis.call('DEL',KEYS[1]); return 'published'
            """);
        options.MaintenanceScripts.Add("auth-recovery-lease", """
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if not ok or type(meta)~='table' or meta.schemaVersion~=1 or meta.generation~=ARGV[1] or meta.serverRunId~=ARGV[2] or (meta.state~='closed' and meta.state~='ready') then return 'stale' end
            if #ARGV[1]~=32 or not ARGV[1]:match('^[0-9a-f]+$') or #ARGV[3]~=32 or not ARGV[3]:match('^[0-9a-f]+$')
              or ARGV[2]=='' or ARGV[4]=='' or ARGV[5]=='' then return 'invalid' end
            local old=redis.call('GET','auth:recovery:lease')
            if old then local valid,lease=pcall(cjson.decode,old); if not valid or type(lease)~='table' or lease.schemaVersion~=1 or lease.leaseId~=ARGV[3]
              or lease.generation~=ARGV[1] or lease.serverRunId~=ARGV[2] or lease.authWatermark~=ARGV[4] or lease.dmsWatermark~=ARGV[5] then return 'stale' end end
            local ttl=tonumber(ARGV[6]); if not ttl or ttl<=0 or ttl>300000 then return 'invalid' end
            if ARGV[7]~='true' and ARGV[7]~='false' then return 'invalid' end
            redis.call('SET','auth:recovery:lease',cjson.encode({schemaVersion=1,generation=ARGV[1],serverRunId=ARGV[2],leaseId=ARGV[3],authWatermark=ARGV[4],dmsWatermark=ARGV[5],approved=ARGV[7]=='true'}),'PX',ttl)
            return 'leased'
            """);
        options.MaintenanceScripts.Add("auth-recovery-release", """
            local raw=redis.call('GET','auth:recovery:lease'); local lease=nil
            if raw then local ok,value=pcall(cjson.decode,raw); if not ok then return 'stale' end; lease=value end
            if lease and (lease.leaseId~=ARGV[3] or lease.generation~=ARGV[1] or lease.serverRunId~=ARGV[2]) then return 'stale' end
            local ok,meta=pcall(cjson.decode,redis.call('GET','security:meta') or '')
            if ARGV[4]=='abort' and ok and meta.generation==ARGV[1] and meta.serverRunId==ARGV[2]
              and ((lease and lease.leaseId==ARGV[3]) or (not lease and meta.authRecoveryLeaseId==ARGV[3])) then
              meta.state='closed'; redis.call('SET','security:meta',cjson.encode(meta))
            end
            if lease then redis.call('DEL','auth:recovery:lease') end
            return 'released'
            """);
    }
}
