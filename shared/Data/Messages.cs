namespace Professional.Shared.Data;

public static class Messages
{
    public static string OnDeathHideoutFailed()
    {
        return
            "You died, but you have no hideout on a valid map yet.\n\n" +
            "With no hideout to send you to, you stayed where you fell.\n" +
            "Bind your hideout to a door with the PROFESSIONAL menu in your inventory.";
    }
}
