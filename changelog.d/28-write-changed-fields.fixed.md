- Only the fields that changed since the last sync are written. A title or status change no longer rewrites the
  description on the other side as plain text, so its formatting (tables, lists, images, mentions) is kept. The table
  `SyncItems` stores a hash per field (`TitleHash`, `DescriptionHash`, `StatusHash`); a pair saved before writes every
  field once. Loop prevention is unchanged: the stored hash still covers the whole item, and the echo of a partial
  write is `NoChange` (#28).
