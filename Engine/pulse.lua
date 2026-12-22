-- Only built-in functions are permitted. Configuration is numeric data, never Lua.
local allow={fake=fake, multisplit=multisplit, multidisorder=multidisorder,
    fakedsplit=fakedsplit, fakeddisorder=fakeddisorder, hostfakesplit=hostfakesplit}
local function load_plans(file)
    local result={}
    for line in io.lines(file) do
        local rule=line:match("|(.+)")
        if rule then
            local chain={}
            for part in rule:gmatch("%S+") do
                local op=part:match("^[^:]+")
                if op~="pass" then
                    local args={}
                    for word in part:gmatch(":([^:]+)") do
                        local k,v=word:match("^([^=]+)=(.*)$")
                        args[k or word]=v or ""
                    end
                    table.insert(chain,{op=assert(allow[op],op),args=args})
                end
            end
            table.insert(result,chain)
        end
    end
    return result
end
local tls=load_plans("plans.txt")
local udp=load_plans("voice.txt")
assert(#tls==32 and #udp==9)
local quic={"voice","q2","q3"}
local last={1,2,1,1}
local function rules()
    local f=io.open("active.cfg","r")
    if f then
        local a,b,c,d=f:read("*n","*n","*n","*n")
        f:close()
        if d then last={a,b,c,d} end
    end
    return last
end
local function write(file,s)
    print("PL|"..file.."|"..s)
    io.stdout:flush()
end
local function run(ctx,d,chain)
    if not chain then return VERDICT_PASS end
    local old=d.arg
    local verdict=VERDICT_PASS
    for _,step in ipairs(chain) do
        d.arg={}
        for k,v in pairs(step.args) do d.arg[k]=v end
        verdict=verdict_aggregate(verdict,step.op(ctx,d))
    end
    d.arg=old
    return verdict
end
local function dispatch(ctx,d)
    if not d.outgoing or not d.track then return VERDICT_PASS end
    local st=d.track.lua_state
    local key=d.arg.key
    local n=st.pl_index
    if n==nil then
        if key=="test" then
            local sport=d.dis.tcp.th_sport
            if sport<49152 then return VERDICT_PASS end
            n=1+sport%32
            write("probe"..n..".ack",tostring(sport))
        else
            n=rules()[tonumber(key)] or 0
        end
        st.pl_index=n
        if pl_selftest and key~="test" then write("hot",key..":"..tostring(n)) end
    end
    if n<=0 then return VERDICT_PASS end
    if key=="4" and d.dis.tcp and d.l7payload~="tls_client_hello" then
        return run(ctx,d,{{op=multisplit,args={pos="1,8",payload="all"}}})
    end
    if key=="3" then return run(ctx,d,udp[n]) end
    if d.dis.udp then
        if n==32 then return VERDICT_PASS end
        return run(ctx,d,{{op=fake,args={blob=quic[1+(n-1)%3],repeats="6"}}})
    end
    return run(ctx,d,tls[n])
end
function pl_select(ctx,d)
    local ok,res=pcall(dispatch,ctx,d)
    if ok then return res end
    write("pl.error",string.sub(tostring(res),1,180))
    return VERDICT_PASS
end
-- Per-second total payload at Googlevideo. No hostnames, addresses or content are logged.
local amount,second=0,0
function pl_rate(ctx,d)
    if not d.outgoing and d.track and d.track.lua_state.pl_index and d.track.lua_state.pl_index>0 and d.dis.payload then
        local s=os.time()
        if s~=second then
            if second>0 then write("yt.rate",tostring(second).." "..tostring(amount)) end
            second=s
            amount=0
        end
        amount=amount+#d.dis.payload
    end
    return VERDICT_PASS
end
local init=rules();write("pl.ready",tostring(init[1]).." "..tostring(init[2]))
