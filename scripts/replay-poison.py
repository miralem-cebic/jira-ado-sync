#!/usr/bin/env python3
"""
Moves the messages of the poison queue back to the delivery queue (ADR 0010, docs/runbooks/poison-queue.md).

A message whose raw body is missing in the raw-deliveries container cannot be replayed. It stays in the poison queue and
is reported. The messages are read with the same Base64 encoding that the Functions queue trigger uses.

Usage, with the account and your Entra ID sign-in (az login), when the account allows no shared keys (ADR 0017):
    AZURE_STORAGE_ACCOUNT_NAME="<account>" python3 scripts/replay-poison.py [--dry-run] [--limit 32]

or with a connection string:
    AZURE_STORAGE_CONNECTION_STRING="<storage connection string>" python3 scripts/replay-poison.py [--dry-run] [--limit 32]

Both come from the environment, so that they stay off the command line, where other processes and the shell history can
read them. The sign-in needs Storage Queue Data Contributor and Storage Blob Data Reader on the account.
"""

import argparse
import json
import os
import sys

from azure.storage.blob import BlobClient
from azure.storage.queue import QueueClient, TextBase64DecodePolicy, TextBase64EncodePolicy

POISON_QUEUE = "sync-deliveries-poison"
DELIVERY_QUEUE = "sync-deliveries"
RAW_CONTAINER = "raw-deliveries"


class Storage:
    """The storage account, reached with a connection string or with the Entra ID sign-in."""

    def __init__(self, connection_string: str | None, account: str | None):
        self.connection_string = connection_string
        self.account = account
        self.credential = None
        if not connection_string:
            from azure.identity import DefaultAzureCredential  # only needed without a connection string

            self.credential = DefaultAzureCredential()

    def queue(self, name: str) -> QueueClient:
        policies = {"message_encode_policy": TextBase64EncodePolicy(), "message_decode_policy": TextBase64DecodePolicy()}
        if self.connection_string:
            return QueueClient.from_connection_string(self.connection_string, name, **policies)
        return QueueClient(f"https://{self.account}.queue.core.windows.net", name, credential=self.credential, **policies)

    def body_exists(self, blob_name: str) -> bool:
        if self.connection_string:
            blob = BlobClient.from_connection_string(self.connection_string, RAW_CONTAINER, blob_name)
        else:
            blob = BlobClient(f"https://{self.account}.blob.core.windows.net", RAW_CONTAINER, blob_name, credential=self.credential)
        return blob.exists()


def main() -> int:
    parser = argparse.ArgumentParser(description="Replay the poison queue of the delivery queue (ADR 0010).")
    parser.add_argument("--dry-run", action="store_true", help="List the messages and their bodies, change nothing.")
    parser.add_argument("--limit", type=int, default=32, help="Most messages to handle in one run (1 to 32).")
    args = parser.parse_args()
    if not 1 <= args.limit <= 32:
        parser.error("--limit must be between 1 and 32")
    connection_string = os.environ.get("AZURE_STORAGE_CONNECTION_STRING")
    account = os.environ.get("AZURE_STORAGE_ACCOUNT_NAME")
    if not connection_string and not account:
        parser.error("set AZURE_STORAGE_ACCOUNT_NAME (with az login) or AZURE_STORAGE_CONNECTION_STRING")

    storage = Storage(connection_string, account)
    poison = storage.queue(POISON_QUEUE)
    delivery = storage.queue(DELIVERY_QUEUE)

    # A dry run only peeks. Receiving would hide the messages for the visibility timeout, and a real run started right
    # after would find nothing.
    if args.dry_run:
        messages = poison.peek_messages(max_messages=args.limit)
    else:
        messages = poison.receive_messages(max_messages=args.limit)

    replayed = 0
    missing = 0
    for message in messages:
        try:
            payload = json.loads(message.content)
            blob_name = payload["blobName"]
            source = payload["source"]
        except (TypeError, KeyError, ValueError):
            print(f"unreadable message {message.id}: left in the poison queue")
            missing += 1
            continue

        if not storage.body_exists(blob_name):
            print(f"{source} {blob_name}: body is gone, left in the poison queue")
            missing += 1
            continue

        if args.dry_run:
            print(f"{source} {blob_name}: would be replayed")
            continue

        delivery.send_message(message.content)
        poison.delete_message(message.id, message.pop_receipt)
        print(f"{source} {blob_name}: replayed")
        replayed += 1

    print(f"replayed {replayed}, left {missing} in the poison queue" + (" (dry run)" if args.dry_run else ""))
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
