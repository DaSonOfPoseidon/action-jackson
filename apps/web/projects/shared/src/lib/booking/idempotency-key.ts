import { uuidV4 } from './uuid';

// The Idempotency-Key of the request a form sent last, and the request (as text) it belongs to. The API answers a retry of the same
// request with its first result and refuses (a 422) a key used for another body, so the key stays while the body is the same and is
// new for any change. One holder per form: the four public forms that send a key (lan and car, consultation and booking) each keep one.
export class IdempotencyKeys {
  private key = '';
  private signature = '';

  keyFor(body: object): string {
    const signature = JSON.stringify(body);
    if (signature !== this.signature || !this.key) {
      this.signature = signature;
      this.key = uuidV4();
    }
    return this.key;
  }
}
