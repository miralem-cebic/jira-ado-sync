- An ADO delivery finds its pair with two point reads instead of a scan of the mapping's partition: each pair has an
  index row `ado:<work item id>` in the same partition, written in one transaction with it. Pairs saved before are
  still found by the partition query, and their next save adds the index row (#46).
