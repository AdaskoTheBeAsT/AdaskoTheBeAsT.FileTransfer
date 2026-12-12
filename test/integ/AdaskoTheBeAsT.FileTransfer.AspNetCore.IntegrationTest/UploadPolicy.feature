Feature: Validated file uploads
  Both upload modes must enforce the same MIME, scanner and authorization policies before storing files.

  Scenario Outline: Store validated bytes even if the browser gives the wrong content type
    Given the scanner returns Clean
    And a plain text file declared as PDF
    When the owner posts the file to the <mode> endpoint
    Then the HTTP response is 200
    And the scanner and storage receive the original plain text bytes
    And there are no staged files left

    Examples:
      | mode      |
      | buffered  |
      | streaming |

  Scenario Outline: Stop disallowed MIME before scanning
    Given a PDF file declared as plain text
    When the owner posts the file to the <mode> endpoint
    Then the HTTP response is 415
    And the error code is MimeNotAllowed
    And the scanner was not called
    And nothing was stored
    And there are no staged files left

    Examples:
      | mode      |
      | buffered  |
      | streaming |

  Scenario Outline: Do not store files without a clean scan
    Given the scanner returns <verdict>
    And a plain text file declared as PDF
    When the owner posts the file to the <mode> endpoint
    Then the HTTP response is <status>
    And the error code is <error>
    And the scanner was called once
    And nothing was stored
    And there are no staged files left

    Examples:
      | mode      | verdict     | status | error              |
      | buffered  | Infected    | 422    | Malware            |
      | streaming | Infected    | 422    | Malware            |
      | buffered  | Incomplete  | 422    | ScanIncomplete     |
      | streaming | Incomplete  | 422    | ScanIncomplete     |
      | buffered  | Unavailable | 503    | ScannerUnavailable |
      | streaming | Unavailable | 503    | ScannerUnavailable |

  Scenario Outline: Require authentication and the upload policy
    Given a plain text file declared as PDF
    When <caller> posts the file to the <mode> endpoint
    Then the HTTP response is <status>
    And the scanner was not called
    And nothing was stored
    And there are no staged files left

    Examples:
      | caller    | mode      | status |
      | anonymous | buffered  | 401    |
      | anonymous | streaming | 401    |
      | other     | buffered  | 403    |
      | other     | streaming | 403    |
