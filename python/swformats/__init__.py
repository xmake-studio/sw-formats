"""Read and write Sandbox World file formats: .structure, .save and .swmap."""

from ._binary import FormatError
from .catalog import BlockCatalog, BlockInfo, MapCatalog
from . import nrbf, structure, save, swmap

__version__ = "0.1.0"

__all__ = ["FormatError", "BlockCatalog", "BlockInfo", "MapCatalog", "nrbf", "structure", "save", "swmap"]
