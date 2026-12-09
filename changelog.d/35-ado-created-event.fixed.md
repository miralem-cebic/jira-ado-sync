- "Work item created" deliveries are parsed instead of dropped as unsupported: their `resource.fields` holds the plain
  values of the whole work item. A work item the sync created is recognised as its own echo, one created by a person
  is `NotLinked` (#35).
