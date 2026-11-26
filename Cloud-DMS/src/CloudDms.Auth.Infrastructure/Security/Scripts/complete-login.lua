local t=redis.call('TIME')
local now=tonumber(t[1])*1000+math.floor(tonumber(t[2])/1000)
local window=1800000
local raw=redis.call('GET',KEYS[1])
local state={failures={},lockedUntil=0}
if raw then
  if #raw>4096 then return '{}' end
  local ok,value=pcall(cjson.decode,raw)
  if not ok or type(value)~='table' or type(value.failures)~='table' or #value.failures>5
    or type(value.lockedUntil)~='number' or value.lockedUntil<0 or value.lockedUntil%1~=0 then return '{}' end
  if (value.lockedUntil==0 and #value.failures>=5) or (value.lockedUntil>0 and #value.failures~=5) then return '{}' end
  for index,at in pairs(value.failures) do
    if type(index)~='number' or index<1 or index>#value.failures or index%1~=0 then return '{}' end
    if type(at)~='number' or at<0 or at%1~=0 or at>now then return '{}' end
  end
  state=value
end
local function result(allowed,failures,untilTime)
  return cjson.encode({allowed=allowed,failures=failures,lockedUntil=untilTime>0 and untilTime or cjson.null,
    retryAfterSeconds=untilTime>now and math.ceil((untilTime-now)/1000) or 0})
end
-- A locked request never refreshes TTL or clears counters, including correct passwords.
if state.lockedUntil>now then return result(false,#state.failures,state.lockedUntil) end
if state.lockedUntil>0 then state={failures={},lockedUntil=0} end
local recent={}
for _,at in ipairs(state.failures) do if at>now-window then table.insert(recent,at) end end
state.failures=recent
if ARGV[1]=='get' then return result(true,#recent,0) end
if ARGV[1]=='success' then redis.call('DEL',KEYS[1]); return result(true,0,0) end
if ARGV[1]~='failure' then return '{}' end
table.insert(recent,now)
if #recent>=5 then state.lockedUntil=now+window end
redis.call('SET',KEYS[1],cjson.encode(state),'PX',window)
return result(state.lockedUntil==0,#recent,state.lockedUntil)
