local previous = nil
local function report()
    local profile = mp.get_property("current-tracks/audio/codec-profile", "")
    if profile ~= previous and (profile ~= "" or previous ~= nil) then
        mp.msg.info("PRO_ATMOS_PROFILE " .. (profile ~= "" and profile or "—"))
    end
    previous = profile
end
mp.register_event("playback-restart", report)
mp.add_periodic_timer(0.5, report)
