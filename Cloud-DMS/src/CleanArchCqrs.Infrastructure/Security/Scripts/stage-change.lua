-- Mỗi batch tối đa 32 key; raw JSON snapshot được giữ nguyên trong staging.
if #ARGV[1] > 2097152 then return 'invalid' end
redis.call('SET', KEYS[1], ARGV[1], 'EX', 3600)
return 'staged'
