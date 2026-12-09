- A change that was undone on its side before it was synced is no longer written afterwards, when its write failed and
  was retried or its webhook came late. An event that matches the stored state now stores its time for its side, and an
  older event of that side is stale; the other side's events are not affected (#77, ADR 0019).
