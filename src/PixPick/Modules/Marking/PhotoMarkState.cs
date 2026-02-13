namespace PixPick.Modules.Marking;

public sealed class PhotoMarkState
{
    public int? Rating { get; set; }
    public bool Rejected { get; set; }
    public bool AutoRejectedBySkip { get; set; }

    public bool IsPick => !Rejected && Rating is >= 3;
}

