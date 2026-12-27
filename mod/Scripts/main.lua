-- SmartTV Live
-- SmartTV runs Binaries\Win64\yt-dlp\yt-dlp.exe. This puts the relay there under
-- that name, with the real yt-dlp, ffmpeg and deno next to it. All of them come
-- from this mod's own Runtime folder. Once they are in place it does nothing.

local source = debug.getinfo(1, "S").source:gsub("^@", ""):gsub("[^\\/]+[\\/][^\\/]+$", "") .. "Runtime\\"
local target = "yt-dlp\\" -- the game runs in Binaries\Win64
local RELAY, REAL = "yt-dlp.exe", "yt-dlp-real.exe"

local function log(text)
    print("[SmartTV Live] " .. text .. "\n")
end

local function read(path)
    local file = io.open(path, "rb")
    if not file then return nil end
    local data = file:read("a")
    file:close()
    return data
end

local function size(path)
    local file = io.open(path, "rb")
    if not file then return nil end
    local bytes = file:seek("end")
    file:close()
    return bytes
end

-- Written under another name first, so a copy that is cut short is never used.
local function copy(name)
    local from = assert(io.open(source .. name, "rb"))
    local temporary = target .. name .. ".part"
    local to = assert(io.open(temporary, "wb"))
    for block in from:lines(4 * 1024 * 1024) do assert(to:write(block)) end
    from:close()
    assert(to:close())
    os.remove(target .. name)
    assert(os.rename(temporary, target .. name))
end

local function install()
    local missing = {}
    for _, name in ipairs({ "ffmpeg\\ffmpeg.exe", "deno.exe" }) do
        if size(target .. name) ~= size(source .. name) then missing[#missing + 1] = name end
    end
    local current = size(target .. RELAY)
    local hasRelay = current and current < 1024 * 1024 and read(target .. RELAY) == read(source .. RELAY)
    if hasRelay and #missing == 0 and size(target .. REAL) then return log("ready") end

    log("installing, this takes a few seconds and happens once")
    if not size(target .. "ffmpeg\\ffmpeg.exe") then os.execute("mkdir yt-dlp\\ffmpeg 2>nul") end
    for _, name in ipairs(missing) do copy(name) end
    if current and current > 1024 * 1024 then
        -- The real one, downloaded by SmartTV: newer than ours, so keep it.
        os.remove(target .. REAL)
        assert(os.rename(target .. RELAY, target .. REAL))
    elseif not size(target .. REAL) then
        copy(REAL)
    end
    if not hasRelay then copy(RELAY) end
    log("installed")
end

local ok, problem = pcall(install)
if not ok then
    log("could not install: " .. tostring(problem))
    log("Close the game and end every yt-dlp.exe in the Task Manager, then try again.")
end
