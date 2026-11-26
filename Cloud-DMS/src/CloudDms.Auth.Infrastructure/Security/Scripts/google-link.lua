local kind,mode,data,proof=ARGV[1],ARGV[2],ARGV[3],ARGV[4]
local t=redis.call('TIME'); local now=t[1]*1000+math.floor(t[2]/1000)
if mode=='put' then
  local value={data=data,proof=proof,attempts=0,sentAt=now}
  if redis.call('SET',KEYS[1],cjson.encode(value),'PX',300000,'NX') then return 'ok' end
  return 'invalid'
end
local raw=redis.call('GET',KEYS[1]); if not raw then return 'invalid' end
local value=cjson.decode(raw)
if type(value.data)~='string' or type(value.proof)~='string' or type(value.attempts)~='number' or value.attempts<0 or value.attempts>=5 or type(value.sentAt)~='number' then return redis.error_reply('invalid security state') end
if kind=='state' then
  local state=cjson.decode(value.data)
  if state.Correlation~=proof then return 'invalid' end
  redis.call('DEL',KEYS[1]); return value.data
end
if mode=='read' then return value.data end
if mode=='resend' then
  local retry=60000-(now-value.sentAt)
  if retry>0 then return 'wait:'..math.ceil(retry/1000) end
  value.proof=proof; value.sentAt=now
  redis.call('SET',KEYS[1],cjson.encode(value),'KEEPTTL'); return value.data
end
if mode=='consume' then
  if proof~='password' and proof~=value.proof then
    value.attempts=value.attempts+1
    if value.attempts>=5 then redis.call('DEL',KEYS[1]) else redis.call('SET',KEYS[1],cjson.encode(value),'KEEPTTL') end
    return 'invalid'
  end
  redis.call('DEL',KEYS[1]); return value.data
end
return 'invalid'
